#!/usr/bin/env python3
"""Ghost cursor engine: every pointer device can have a cursor of its own.

Watches pointer devices come and go. When an external mouse shows up for the
first time the overlay asks whether it gets its own cursor; the answer is
remembered. The profile then follows from what's plugged in:

  no mouse said yes  -> one cursor, nothing grabbed (niri as usual)
  some mice said yes -> the first of them drives the real cursor untouched;
                        the touchpad and any further yes-mice each get a ghost

So the real cursor always has a live device behind it: unplug the mouse and the
touchpad is released straight back to niri.

A ghost is drawn by the overlay (shell.qml). It clicks, drags and scrolls by
borrowing the real pointer through niri's wlr-virtual-pointer: jump to the
ghost, act, jump back. The overlay tells us where "back" is.

stdout -> overlay:  "g+ ID N" ghost N appeared, "g- ID" gone, "m ID X Y" moved,
                    "c ID B" clicked button B, "p" where's the real pointer?,
                    "ask ID NAME" own cursor for this device?, "unask ID"
stdin  <- overlay:  "r X Y" real pointer is here, "yes ID" / "no ID" / "skip ID"
"""
import errno, json, os, select, socket, struct, sys, time
import evdev
from evdev import ecodes as e

W, H = int(sys.argv[1]), int(sys.argv[2])

# Feel. Touchpad distances are millimetres, speeds mm/s.
SLOW_GAIN, FAST_GAIN, FAST_SPEED = 6.0, 22.0, 160.0   # px per mm
SCROLL_GAIN = 6.0                                      # scroll px per mm
NATURAL_SCROLL = True          # touchpad; mice scroll the traditional way
MOUSE_GAIN = 1.0
TAP_MS, TAP_MM = 180, 2.0
TAP_DRAG_MS = 180             # after a tap, touch again within this to drag
SCROLL_RETURN_MS = 350         # hand the real pointer back after scrolling stops
PROBE_TIMEOUT_MS = 200

STATE = os.path.join(os.environ.get("XDG_STATE_HOME", os.path.expanduser("~/.local/state")), "ghost-cursor")
ANSWERS = os.path.join(STATE, "answers.json")
BTN = {1: e.BTN_LEFT, 2: e.BTN_RIGHT, 3: e.BTN_MIDDLE}


def out(line):
    try:
        sys.stdout.write(line + "\n"); sys.stdout.flush()
    except BrokenPipeError:
        sys.exit(0)


def log(msg):
    print("ghost:", msg, file=sys.stderr, flush=True)


def now_ms():
    return int(time.monotonic() * 1000)


# --- a tiny wayland client: just enough for zwlr_virtual_pointer_v1 ----------

class VirtualPointer:
    def __init__(self):
        path = os.path.join(os.environ["XDG_RUNTIME_DIR"], os.environ.get("WAYLAND_DISPLAY", "wayland-0"))
        self.sock = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        self.sock.connect(path)
        self.buf = b""
        self.send(1, 1, self.u(2))           # wl_display.get_registry -> 2
        self.send(1, 0, self.u(3))           # wl_display.sync -> 3 (ids must be handed out in order)
        mgr, done = None, False
        while not done:
            for obj, op, args in self.events():
                if obj == 2 and op == 0:      # wl_registry.global
                    name, n = struct.unpack_from("<II", args)
                    if args[8:8 + n - 1] == b"zwlr_virtual_pointer_manager_v1":
                        mgr = name
                elif obj == 3 and op == 0:
                    done = True
        if mgr is None:
            sys.exit("ghost: compositor has no zwlr_virtual_pointer_manager_v1")
        self.send(2, 0, self.u(mgr) + self.s(b"zwlr_virtual_pointer_manager_v1") + self.u(1) + self.u(4))
        self.send(4, 0, self.u(0) + self.u(5))   # create_virtual_pointer(seat=null) -> 5

    @staticmethod
    def u(v): return struct.pack("<I", v & 0xFFFFFFFF)

    @staticmethod
    def i(v): return struct.pack("<i", int(v))

    @staticmethod
    def f(v): return struct.pack("<i", int(round(v * 256)))

    @staticmethod
    def s(b):
        b += b"\0"
        return struct.pack("<I", len(b)) + b + b"\0" * (-len(b) % 4)

    def send(self, obj, op, args=b""):
        self.sock.sendall(struct.pack("<II", obj, (8 + len(args)) << 16 | op) + args)

    def events(self):
        self.buf += self.sock.recv(65536) or sys.exit("ghost: compositor went away")
        while len(self.buf) >= 8:
            obj, so = struct.unpack_from("<II", self.buf)
            size = so >> 16
            if len(self.buf) < size:
                break
            args, self.buf = self.buf[8:size], self.buf[size:]
            if obj == 1 and so & 0xFFFF == 0:
                sys.exit(f"ghost: wayland error {args!r}")
            yield obj, so & 0xFFFF, args

    def drain(self):
        for _ in self.events():
            pass

    def warp(self, x, y):
        self.send(5, 1, self.u(now_ms()) + self.u(int(x)) + self.u(int(y)) + self.u(W) + self.u(H))
        self.send(5, 4)

    def button(self, code, pressed):
        self.send(5, 2, self.u(now_ms()) + self.u(code) + self.u(1 if pressed else 0))
        self.send(5, 4)

    def scroll(self, dx, dy):                              # continuous, from a touchpad
        t = self.u(now_ms())
        self.send(5, 5, self.u(1))                         # axis_source finger
        if dy: self.send(5, 3, t + self.u(0) + self.f(dy))
        if dx: self.send(5, 3, t + self.u(1) + self.f(dx))
        self.send(5, 4)

    def scroll_stop(self):
        t = self.u(now_ms())
        self.send(5, 5, self.u(1))
        self.send(5, 6, t + self.u(0))
        self.send(5, 6, t + self.u(1))
        self.send(5, 4)

    def wheel(self, axis, clicks):                         # discrete, from a mouse wheel
        self.send(5, 5, self.u(0))                         # axis_source wheel
        self.send(5, 7, self.u(now_ms()) + self.u(axis) + self.f(15 * clicks) + self.i(clicks))
        self.send(5, 4)


# --- borrowing the real pointer ------------------------------------------------

class Pointer:
    """The one real pointer, lent to ghosts for clicks, drags and scrolls."""

    def __init__(self, vp):
        self.vp = vp
        self.home = None        # where the real pointer was before we borrowed it
        self.borrowed = False
        self.waiting = None     # when we asked the overlay where it is
        self.queue = []
        self.ghosts = set()

    def borrow(self, action):
        if self.borrowed:
            action(); return
        self.queue.append(action)
        if self.waiting is None:
            self.waiting = now_ms()
            out("p")

    def answered(self, home):
        if self.waiting is None:
            return
        self.waiting, self.home, self.borrowed = None, home, True
        q, self.queue = self.queue, []
        for a in q:
            a()
        self.maybe_return()

    def maybe_return(self):
        if self.borrowed and not self.queue and not any(g.busy() for g in self.ghosts):
            if self.home:
                self.vp.warp(*self.home)
            self.borrowed, self.home = False, None

    def release_all(self):
        for g in self.ghosts:
            g.drop()
        self.maybe_return()

    def tick(self):
        if self.waiting is not None and now_ms() - self.waiting > PROBE_TIMEOUT_MS:
            self.answered(None)          # overlay never answered: act, don't return
        for g in list(self.ghosts):
            g.tick()


class Ghost:
    def __init__(self, ptr, gid):
        self.ptr, self.id = ptr, gid
        self.x, self.y = W / 2, H / 2
        self.held = set()
        self.scroll_until = 0
        self.tap_at = 0         # a one-finger tap waiting to see if it becomes a drag

    def busy(self):
        return bool(self.held or self.scroll_until or self.tap_at)

    def here(self):
        self.ptr.vp.warp(self.x, self.y)

    def move(self, dx, dy):
        self.x = min(max(self.x + dx, 0), W - 1)
        self.y = min(max(self.y + dy, 0), H - 1)
        out(f"m {self.id} {self.x:.1f} {self.y:.1f}")
        if self.ptr.borrowed and self.busy():
            self.here()

    def press(self, n):
        code = BTN[n]
        def go():
            self.here(); self.held.add(code); self.ptr.vp.button(code, True); out(f"c {self.id} {n}")
        self.ptr.borrow(go)

    def release(self, n):
        code = BTN[n]
        def go():
            if code in self.held:
                self.held.discard(code); self.ptr.vp.button(code, False)
            self.ptr.maybe_return()
        if self.ptr.borrowed or self.ptr.queue:
            self.ptr.borrow(go)

    def click(self, n):
        self.press(n); self.release(n)

    def scroll(self, dx, dy):
        def go():
            self.here(); self.ptr.vp.scroll(dx, dy)
        self.scroll_until = now_ms() + SCROLL_RETURN_MS
        self.ptr.borrow(go)

    def wheel(self, axis, clicks):
        def go():
            self.here(); self.ptr.vp.wheel(axis, clicks)
        self.scroll_until = now_ms() + SCROLL_RETURN_MS
        self.ptr.borrow(go)

    def tick(self):
        if self.tap_at and now_ms() >= self.tap_at:    # no second touch came: plain click
            self.tap_at = 0
            self.click(1)
        if self.scroll_until and now_ms() > self.scroll_until:
            self.scroll_until = 0
            if self.ptr.borrowed:
                self.ptr.vp.scroll_stop()
            self.ptr.maybe_return()

    def drop(self):
        """Let go of anything held (device vanished or lost its ghost)."""
        if self.ptr.borrowed:
            for code in list(self.held):
                self.ptr.vp.button(code, False)
        self.held.clear()
        self.scroll_until = 0


# --- inputs ---------------------------------------------------------------------

class TouchpadInput:
    TOOLS = {e.BTN_TOOL_FINGER: 1, e.BTN_TOOL_DOUBLETAP: 2, e.BTN_TOOL_TRIPLETAP: 3,
             e.BTN_TOOL_QUADTAP: 4, e.BTN_TOOL_QUINTTAP: 5}

    def __init__(self, dev, ghost):
        self.g = ghost
        self.rx = dev.absinfo(e.ABS_X).resolution or 30
        self.ry = dev.absinfo(e.ABS_Y).resolution or 30
        self.fingers = 0
        self.cur = {}
        self.last = None      # last position (mm) and time
        self.touch = None     # [start ms, max fingers, travelled mm] for taps
        self.clicked = None   # ghost button held by the physical click
        self.dragging = False # tap-and-drag in progress

    def feed(self, ev):
        g = self.g
        if ev.type == e.EV_KEY and ev.code in self.TOOLS:
            if ev.value:
                self.fingers = self.TOOLS[ev.code]
            elif self.fingers == self.TOOLS[ev.code]:
                self.fingers = 0
            self.last = None                     # finger count changed: no jump
            if self.touch and self.fingers:
                self.touch[1] = max(self.touch[1], self.fingers)
        elif ev.type == e.EV_KEY and ev.code == e.BTN_TOUCH:
            if ev.value:
                self.touch = [now_ms(), max(self.fingers, 1), 0.0]
                if g.tap_at:                     # tap, then down again: tap-and-drag
                    g.tap_at = 0
                    self.dragging = True
                    g.press(1)
            else:
                t = self.touch
                tap = t and self.clicked is None and now_ms() - t[0] < TAP_MS and t[2] < TAP_MM
                if self.dragging:
                    self.dragging = False
                    g.release(1)
                    if tap:
                        g.click(1)               # it was tap-tap: a double click
                elif tap and t[1] == 1:
                    g.tap_at = now_ms() + TAP_DRAG_MS   # wait: might be the start of a drag
                elif tap:
                    g.click(min(t[1], 3))
                self.touch, self.last = None, None
        elif ev.type == e.EV_KEY and ev.code == e.BTN_LEFT:
            if ev.value:
                if g.tap_at:                     # a pending tap lands before the press
                    g.tap_at = 0
                    g.click(1)
                self.clicked = 2 if self.fingers == 2 else 3 if self.fingers >= 3 else 1
                g.press(self.clicked)
                if self.touch: self.touch[2] = TAP_MM   # a press is never also a tap
            elif self.clicked:
                g.release(self.clicked); self.clicked = None
        elif ev.type == e.EV_ABS and ev.code in (e.ABS_X, e.ABS_Y):
            self.cur[ev.code] = ev.value
        elif ev.type == e.EV_SYN and ev.code == e.SYN_REPORT and self.cur:
            t = ev.timestamp()
            if self.last is None:
                self.last = ((self.cur.get(e.ABS_X, 0) / self.rx, self.cur.get(e.ABS_Y, 0) / self.ry), t)
            else:
                (lx, ly), lt = self.last
                mx = self.cur[e.ABS_X] / self.rx if e.ABS_X in self.cur else lx
                my = self.cur[e.ABS_Y] / self.ry if e.ABS_Y in self.cur else ly
                dx, dy = mx - lx, my - ly
                self.last = ((mx, my), t)
                if self.touch:
                    self.touch[2] += (dx * dx + dy * dy) ** 0.5
                if self.fingers == 2 and self.clicked is None:
                    k = -SCROLL_GAIN if NATURAL_SCROLL else SCROLL_GAIN
                    g.scroll(dx * k, dy * k)
                elif self.fingers in (1, 2):
                    speed = (dx * dx + dy * dy) ** 0.5 / max(t - lt, 0.004)
                    gain = SLOW_GAIN + (FAST_GAIN - SLOW_GAIN) * min(speed / FAST_SPEED, 1.0)
                    g.move(dx * gain, dy * gain)
            self.cur = {}


class MouseInput:
    BUTTONS = {e.BTN_LEFT: 1, e.BTN_RIGHT: 2, e.BTN_MIDDLE: 3}

    def __init__(self, dev, ghost):
        self.g = ghost
        self.dx = self.dy = 0

    def feed(self, ev):
        if ev.type == e.EV_REL:
            if ev.code == e.REL_X: self.dx += ev.value
            elif ev.code == e.REL_Y: self.dy += ev.value
            elif ev.code == e.REL_WHEEL: self.g.wheel(0, -ev.value)
            elif ev.code == e.REL_HWHEEL: self.g.wheel(1, ev.value)
        elif ev.type == e.EV_KEY and ev.code in self.BUTTONS:
            (self.g.press if ev.value else self.g.release)(self.BUTTONS[ev.code])
        elif ev.type == e.EV_SYN and ev.code == e.SYN_REPORT and (self.dx or self.dy):
            self.g.move(self.dx * MOUSE_GAIN, self.dy * MOUSE_GAIN)
            self.dx = self.dy = 0


# --- devices and profiles ------------------------------------------------------

def read(path, default=""):
    try:
        with open(path) as f:
            return f.read().strip()
    except OSError:
        return default


def scan():
    """Pointer devices from sysfs + udev's db; needs no access to the nodes."""
    found = {}
    for sysname in os.listdir("/sys/class/input"):
        if not sysname.startswith("event"):
            continue
        base = f"/sys/class/input/{sysname}"
        dev = read(f"{base}/dev")
        if not dev:
            continue
        props = {}
        for line in read(f"/run/udev/data/c{dev}").splitlines():
            if line.startswith("E:") and "=" in line:
                k, v = line[2:].split("=", 1)
                props[k] = v
        bus = int(read(f"{base}/device/id/bustype", "0"), 16)
        if props.get("ID_INPUT_TOUCHPAD") == "1":
            kind = "touchpad"
        elif props.get("ID_INPUT_MOUSE") == "1" and bus in (e.BUS_USB, e.BUS_BLUETOOTH):
            kind = "mouse"
        else:
            continue
        name = read(f"{base}/device/name", sysname)
        key = f"{read(f'{base}/device/id/vendor')}:{read(f'{base}/device/id/product')} {name}"
        found[sysname] = {"name": name, "key": key, "kind": kind}
    return found


class Manager:
    def __init__(self, ptr):
        self.ptr = ptr
        self.devs = {}          # sysname -> info, plus "order"
        self.order = 0
        self.active = {}        # sysname -> (InputDevice, input, ghost)
        self.slots = {}         # sysname -> colour slot of its ghost
        self.asked = set()      # popup up, or skipped, for these (until unplugged)
        self.retry_at = 0
        try:
            with open(ANSWERS) as f:
                self.answers = json.load(f)
        except (OSError, ValueError):
            self.answers = {}

    def save(self):
        os.makedirs(STATE, exist_ok=True)
        tmp = ANSWERS + ".tmp"
        with open(tmp, "w") as f:
            json.dump(self.answers, f, indent=1, sort_keys=True)
        os.replace(tmp, ANSWERS)

    def rescan(self):
        now = scan()
        for s in [s for s in self.devs if s not in now]:
            info = self.devs.pop(s)
            log(f"gone: {info['name']}")
            if s in self.asked:
                self.asked.discard(s); out(f"unask {s}")
        for s, info in now.items():
            if s not in self.devs:
                self.order += 1
                self.devs[s] = dict(info, order=self.order, seen=now_ms())
                log(f"found {info['kind']}: {info['name']}")
        for s, d in self.devs.items():
            if d["kind"] == "mouse" and d["key"] not in self.answers and s not in self.asked:
                self.asked.add(s)
                out(f"ask {s} {d['name']}")
        self.apply()

    def answer(self, s, verdict):
        d = self.devs.get(s)
        if d and verdict in ("yes", "no"):
            self.answers[d["key"]] = verdict == "yes"
            self.save()
        self.apply()

    def wanted(self):
        mice = sorted((d["order"], s) for s, d in self.devs.items()
                      if d["kind"] == "mouse" and self.answers.get(d["key"]) is True)
        if not mice:
            return []                    # one cursor; niri has everything
        pads = [s for s, d in self.devs.items() if d["kind"] == "touchpad"]
        return pads + [s for _, s in mice[1:]]   # first yes-mouse keeps the real cursor

    def apply(self):
        want = self.wanted()
        for s in [s for s in self.active if s not in want]:
            self.close(s)
        self.retry_at = 0
        for s in want:
            if s not in self.active and not self.open(s) and now_ms() - self.devs[s]["seen"] < 5000:
                self.retry_at = now_ms() + 1000      # udev may not have set access yet

    def open(self, s):
        d = self.devs[s]
        try:
            dev = evdev.InputDevice(f"/dev/input/{s}")
            dev.grab()
        except OSError as err:
            if err.errno in (errno.EACCES, errno.EPERM) and now_ms() - d["seen"] >= 4000:
                log(f"no access to {d['name']} ({s}): it needs the udev rule in README")
            return False
        used = set(self.slots.values())
        self.slots[s] = next(i for i in range(len(used) + 1) if i not in used)
        g = Ghost(self.ptr, s)
        inp = (TouchpadInput if d["kind"] == "touchpad" else MouseInput)(dev, g)
        self.active[s] = (dev, inp, g)
        self.ptr.ghosts.add(g)
        out(f"g+ {s} {self.slots[s]}")
        out(f"m {s} {g.x:.1f} {g.y:.1f}")
        log(f"{d['name']} has its own cursor")
        return True

    def close(self, s):
        dev, inp, g = self.active.pop(s)
        g.drop()
        self.ptr.ghosts.discard(g)
        self.ptr.maybe_return()
        self.slots.pop(s, None)
        try:
            dev.ungrab()
        except OSError:
            pass
        dev.close()
        out(f"g- {s}")
        log(f"{self.devs.get(s, {}).get('name', s)} is back on the real cursor")

    def fds(self):
        return {dev.fd: s for s, (dev, _, _) in self.active.items()}

    def pump(self, s):
        dev, inp, _ = self.active[s]
        try:
            for ev in dev.read():
                inp.feed(ev)
        except OSError:                  # unplugged mid-read
            self.close(s)
            self.rescan()

    def shutdown(self):
        self.ptr.release_all()
        for s in list(self.active):
            self.close(s)


def uevents():
    """Kernel hotplug notifications; we only use them as a cue to rescan."""
    try:
        sock = socket.socket(socket.AF_NETLINK, socket.SOCK_DGRAM, 15)   # NETLINK_KOBJECT_UEVENT
        sock.bind((0, 1))
        return sock
    except OSError as err:
        log(f"no hotplug events ({err}); polling instead")
        return None


def main():
    vp = VirtualPointer()
    ptr = Pointer(vp)
    mgr = Manager(ptr)
    hot = uevents()
    rescan_at = [0]              # extra rescans: udev's db lags the kernel event
    mgr.rescan()

    stdin = sys.stdin.buffer.raw
    inbuf = b""
    last_poll = now_ms()
    try:
        while True:
            busy = ptr.waiting is not None or any(g.scroll_until or g.tap_at for g in ptr.ghosts)
            timers = [t for t in (mgr.retry_at, *rescan_at) if t]
            timeout = 0.05 if busy else 2.0
            if timers:
                timeout = min(timeout, max(min(timers) - now_ms(), 0) / 1000)
            fds = mgr.fds()
            watch = [vp.sock, stdin, *fds] + ([hot] if hot else [])
            r, _, _ = select.select(watch, [], [], timeout)

            if vp.sock in r:
                vp.drain()
            if hot and hot in r:
                msg = hot.recv(65536)
                if b"SUBSYSTEM=input" in msg:
                    mgr.rescan()
                    rescan_at[:] = [now_ms() + 300, now_ms() + 1500]
            if stdin in r:
                chunk = os.read(stdin.fileno(), 4096)
                if not chunk:
                    return
                inbuf += chunk
                while b"\n" in inbuf:
                    line, inbuf = inbuf.split(b"\n", 1)
                    p = line.decode(errors="replace").split()
                    if not p:
                        continue
                    if p[0] == "r":
                        ptr.answered((float(p[1]), float(p[2])))
                    elif p[0] in ("yes", "no", "skip") and len(p) > 1:
                        mgr.answer(p[1], p[0])
            for fd, s in fds.items():
                if fd in r and s in mgr.active:
                    mgr.pump(s)

            t = now_ms()
            due = [x for x in rescan_at if x and x <= t]
            if due or (mgr.retry_at and mgr.retry_at <= t) or (not hot and t - last_poll > 2000):
                rescan_at[:] = [x for x in rescan_at if x > t]
                last_poll = t
                mgr.rescan()
            ptr.tick()
    finally:
        mgr.shutdown()


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        pass
