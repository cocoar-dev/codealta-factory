"""A CodeAlta Desktop of its own, with the Factory of this checkout: what the smoke test of the canvas and the pictures
of the docs share.

`Instance` installs the plugin and the service of this checkout into a throwaway CodeAlta profile and starts CodeAlta
Desktop on it, beside the one a person uses. Nothing of ~/.alta is used: the profile, the service folder and the ports
are its own, and all of it is removed at the end (unless it is kept). `Window` talks to the MCP server of that window:
its tools, a script in its page, and alta commands.
"""
import base64, contextlib, ctypes, json, os, shutil, signal, socket, subprocess, sys, tempfile, time, urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def free_port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def pointer():
    """Where the pointer is, in the coordinates of the monitors alta lists (from the top left of the primary one), or
    None where it cannot be read (other systems than macOS)."""
    if sys.platform != "darwin":
        return None
    class Point(ctypes.Structure):
        _fields_ = [("x", ctypes.c_double), ("y", ctypes.c_double)]
    try:
        quartz = ctypes.cdll.LoadLibrary("/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices")
        quartz.CGEventCreate.restype, quartz.CGEventCreate.argtypes = ctypes.c_void_p, [ctypes.c_void_p]
        quartz.CGEventGetLocation.restype, quartz.CGEventGetLocation.argtypes = Point, [ctypes.c_void_p]
        quartz.CFRelease.argtypes = [ctypes.c_void_p]
        event = quartz.CGEventCreate(None)
        if not event:
            return None
        at = quartz.CGEventGetLocation(event)
        quartz.CFRelease(event)
        return at.x, at.y
    except OSError:
        return None


def inside(at, bounds):
    return bounds["x"] <= at[0] < bounds["x"] + bounds["width"] and bounds["y"] <= at[1] < bounds["y"] + bounds["height"]


# Whether the page turned hidden since WATCH_HIDDEN, which starts to watch and says whether it is hidden now.
WATCH_HIDDEN = """() => { if (!window.factoryHiddenWatch) { window.factoryHiddenWatch = true;
    document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'hidden') window.factoryHidden = true; }); }
    window.factoryHidden = document.visibilityState === 'hidden'; return window.factoryHidden; }"""
HIDDEN_SINCE = "() => !!window.factoryHidden || document.visibilityState === 'hidden'"


class Window:
    """The MCP server of the CodeAlta window: its tools, a script in its page, and alta commands."""

    def __init__(self, port):
        self.url = f"http://127.0.0.1:{port}/mcp"
        # What the step follows frame by frame while the window is held in front (in_front): `until` fails at once when the
        # page is hidden then.
        self.frames_for = None

    def result(self, tool, arguments=None):
        """What a tool answered, with every block of its content."""
        body = {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": tool, "arguments": arguments or {}}}
        request = urllib.request.Request(self.url, json.dumps(body).encode(), method="POST",
                                         headers={"Content-Type": "application/json", "Accept": "application/json, text/event-stream"})
        text = urllib.request.urlopen(request, timeout=120).read().decode()
        lines = [line[5:].strip() for line in text.splitlines() if line.startswith("data:")]
        answer = json.loads(lines[-1] if lines else text)
        if "error" in answer:
            raise RuntimeError(f"{tool}: {answer['error']}")
        return answer["result"]

    def call(self, tool, arguments=None):
        return "\n".join(b.get("text", "") for b in self.result(tool, arguments).get("content", []) if b.get("type") == "text")

    def eval(self, function):
        """Runs a JavaScript function in the page and returns what it returned."""
        text = self.call("evaluate_script", {"function": function})
        fenced = text.split("```json", 1)
        return json.loads(fenced[1].split("```", 1)[0]) if len(fenced) == 2 else None

    def alta(self, *args):
        records = [json.loads(line) for line in self.call("alta", {"args": list(args)}).splitlines() if line.startswith("{")]
        error = next((r for r in records if r.get("type") == "alta.error"), None)
        if error:
            raise RuntimeError(f"alta {' '.join(args[:2])}: {error.get('message')}")
        return records

    def until(self, function, what, seconds=30):
        deadline = time.time() + seconds
        if self.frames_for:
            function = f"async () => document.visibilityState === 'hidden' ? {{factoryPageHidden: true}} : await ({function})()"
        while time.time() < deadline:
            try:
                answer = self.eval(function)
                if self.frames_for and isinstance(answer, dict) and answer.get("factoryPageHidden") is True:
                    raise AssertionError(f"the page is hidden: waited for {what}, while {self.frames_for} needs it drawn")
                if answer:
                    return True
            except (RuntimeError, OSError, ValueError):
                pass
            time.sleep(0.5)
        raise AssertionError("waited in vain: " + what)

    def picture(self):
        """The page as it shows now, as the bytes of a PNG."""
        image = next(b for b in self.result("take_screenshot").get("content", []) if b.get("type") == "image")
        return base64.b64decode(image["data"])

    def frame(self):
        """How many milliseconds the page took to draw its next frame, or None when none came within a second."""
        return self.eval("""async () => { const t0 = performance.now(); return await Promise.race([
            new Promise(r => requestAnimationFrame(() => r(Math.round(performance.now() - t0)))), new Promise(r => setTimeout(() => r(null), 1000))]); }""")

    def bring_forward(self, seconds=60):
        """Brings the window to the front of the current desktop, so that its page draws, and waits until it does: returns
        frame(), or None when no frame came within `seconds`. A page that does not draw pauses requestAnimationFrame:
        nothing that animates moves, and React Flow carries out a fit only at the next change of its nodes. CodeAlta says
        such a window is normal, focused and visible (2026-12-15: on a second monitor, behind other windows), while its
        page says hidden. Brought to the front, the page says visible and draws only a while later: more than 15 seconds
        now and then (2026-12-16), so one look right after is not enough."""
        self.alta("window", "place", "main", "--desktop", "current")
        self.alta("window", "focus", "main")
        deadline = time.time() + seconds
        while True:
            drawn = self.frame()
            if drawn is not None or time.time() > deadline:
                return drawn

    def away_from_the_pointer(self):
        """Puts the window on a monitor where the pointer is not, so that a person who works beside the test does not
        cover it. WKWebView says a page is hidden, and draws no frames, while its window is covered whole by others; the
        window opens on the monitor of the person's work, inside a window of theirs as large as the screen (2026-12-17),
        and each of their clicks there put that window over it again, 0.03 to 0.13 s after the press. A window on
        another monitor is covered only when they work there. Nothing changes with a single monitor, or where the
        pointer cannot be read."""
        at = pointer()
        if at is None:
            return
        monitors = [r for r in self.alta("window", "monitors") if r.get("type") == "alta.window.monitor"]
        main = next((r for r in self.alta("window", "list") if r.get("type") == "alta.window.item" and r.get("main")), None)
        try:
            free = [m for m in monitors if not inside(at, m["bounds"])]
            if not free or main is None or (main.get("monitor") or {}).get("id") in {m["id"] for m in free}:
                return
            roomiest = max(free, key=lambda m: m["workArea"]["width"] * m["workArea"]["height"])
            number = str(roomiest["number"])
        except (KeyError, TypeError):
            # A monitor or window alta describes otherwise than expected: the window stays where it is.
            return
        self.alta("window", "place", "main", "--monitor", number, "--state", "normal")

    @contextlib.contextmanager
    def in_front(self, what, seconds=60):
        """Holds the page drawn for what a step follows frame by frame, `what`: puts the window away from the pointer and,
        when its page does not draw, brings it forward and waits up to `seconds` until it does; one that draws is left as
        it is, as each time it takes the keyboard from the person, who clicks back into a window of theirs. A page that
        turns hidden meanwhile fails the step with "the page is hidden": `until` at once, and the block when it ends,
        whatever else it found, since what it read of frames that did not come says nothing."""
        self.away_from_the_pointer()
        started = time.time()
        if (self.frame() is None and self.bring_forward(seconds) is None) or self.eval(WATCH_HIDDEN) is not False:
            state = self.eval("() => ({visibility: document.visibilityState, focus: document.hasFocus()})")
            raise AssertionError(f"the page is hidden ({json.dumps(state)}) after {round(time.time() - started)} s in front: {what} needs it drawn")
        self.frames_for = what
        try:
            yield
        except Exception as error:
            if self.eval(HIDDEN_SINCE):
                raise AssertionError(f"the page is hidden: it turned hidden while {what} was followed") from error
            raise
        finally:
            self.frames_for = None
        if self.eval(HIDDEN_SINCE):
            raise AssertionError(f"the page is hidden: it turned hidden while {what} was followed")

    def drawing(self, what, seconds=60):
        """Makes sure the page draws before a step reads anything that animates, bringing the window forward and waiting
        up to `seconds` for it, and fails the step `what` saying so when it does not, instead of blaming what it would
        have read."""
        if self.frame() is not None:
            return
        started = time.time()
        if self.bring_forward(seconds) is None:
            state = self.eval("() => ({visibility: document.visibilityState, focus: document.hasFocus()})")
            raise AssertionError(f"the window does not draw ({json.dumps(state)}) after {round(time.time() - started)} s in front: {what} needs it drawn")

    def console_errors(self):
        """The errors in the console of the page, a line each, the oldest first: those after the ones seen before a step
        came during it."""
        text = self.call("list_console_messages", {"types": ["error"]})
        return [line.strip() for line in text.splitlines() if "error" in line.lower()]


# The pointer of the board, made up by the page: pressed on an element, moved, and released, each a call of its own, so
# that a drag can be held open between them (a picture of what it shows on its way). The page cannot capture a pointer it
# made up, so the board takes none while it is pressed. An element drawn as strokes, as a mass of a token, is pressed
# where it is drawn: on the frame of its block, a little beside where its line docks, clear of the point on the line; and
# the press counts only where the pointer meets that element there (elementFromPoint), as a person's would. A move goes to
# the middle of an element, or beside it by an offset in pixels, in two steps; a release is where the pointer is.
POINTER = """() => { window.factoryPointer ??= (() => {
    let held = null;
    const center = el => { const r = el.getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; };
    const onStroke = el => {
        const path = el.querySelector('.ff-mass-frame');
        if (!path) return null;
        const total = path.getTotalLength(), named = Number(path.getAttribute('pathLength')) || total;
        const dash = path.getAttribute('stroke-dasharray'), length = dash ? Number(dash.split(/[ ,]+/)[0]) : 0;
        const along = dash ? ((-Number(path.getAttribute('stroke-dashoffset') || 0) + 0.85 * length) % named + named) % named : 0;
        const point = path.getPointAtLength(along * total / named).matrixTransform(path.getScreenCTM());
        return [point.x, point.y];
    };
    const send = (target, type, x, y) => target.dispatchEvent(new PointerEvent(type, {bubbles: true, cancelable: true, pointerId: 7, isPrimary: true, button: 0,
        buttons: type === 'pointerup' ? 0 : 1, clientX: x, clientY: y}));
    return {
        press(from) {
            const board = document.querySelector('.ff-board'), a = document.querySelector(from);
            if (held || !board || !a) return false;
            const [x, y] = a.matches('[data-mass]') ? onStroke(a) ?? [NaN, NaN] : center(a);
            const pressed = a.matches('[data-mass]') ? document.elementFromPoint(x, y) : a;
            if (!pressed || !a.contains(pressed)) return false;
            board.setPointerCapture = () => {};
            held = {board, x, y};
            send(pressed, 'pointerdown', x, y);
            return true;
        },
        move(to, dx = 0, dy = 0) {
            const b = document.querySelector(to);
            if (!held || !b) return false;
            const [x, y] = center(b);
            send(held.board, 'pointermove', (held.x + x + dx) / 2, (held.y + y + dy) / 2);
            send(held.board, 'pointermove', x + dx, y + dy);
            Object.assign(held, {x: x + dx, y: y + dy});
            return true;
        },
        // Where the pointer pressed is now, on the screen; null when none is pressed.
        where() { return held && {x: held.x, y: held.y}; },
        release() {
            if (!held) return false;
            send(held.board, 'pointerup', held.x, held.y);
            delete held.board.setPointerCapture;
            held = null;
            return true;
        }};
})(); return true; }"""


def press(window, source, what):
    """Presses the element `source` of the board with the pointer (see POINTER), once it is there."""
    window.until(f"() => ({POINTER})() && factoryPointer.press({json.dumps(source)})", what, 20)


def move(window, target, what, offset=(0, 0)):
    """Moves the pointer pressed to the middle of the element `target`, or beside it by `offset` in pixels."""
    window.until(f"() => ({POINTER})() && factoryPointer.move({json.dumps(target)}, {offset[0]}, {offset[1]})", what, 20)


def release(window):
    """Releases the pointer pressed where it is."""
    released = window.eval(f"() => ({POINTER})() && factoryPointer.release()")
    assert released, "no pointer was pressed"


def drag(window, source, target, what, offset=(0, 0)):
    """Drags the element `source` of the board onto `target`, or beside it by `offset`; `target` None clicks it."""
    press(window, source, what)
    if target:
        move(window, target, what, offset)
    release(window)


# The preview of continuing is read: its panel holds more than the rows that are there before it, and reads no more.
PREVIEW_READ = ("() => { const panel = document.querySelector('.ff-continue-panel');"
                " return !!panel && panel.getAttribute('aria-busy') === 'false' && panel.querySelectorAll('.ff-happens').length > 2; }")


CONNECTED = "() => (document.querySelector('.ff-app')?.innerText ?? '').split('\\n').includes('connected')"
# What the canvas shows when CodeAlta lost it on the plugin's side (see canvas_lost).
LOST = "() => (document.querySelector('.ff-app')?.innerText ?? '').includes('The canvas cannot reach the plugin')"


class CanvasLost(AssertionError):
    """CodeAlta shows the canvas, and has it not open on the plugin's side: none of its calls gets through, and asking
    again does not help. It happens now and then when a tab moves between windows (about one move in six, CodeAlta
    5.0.1), and is a fault of CodeAlta, not of the Factory: its canvas host answers `unknown` for the instance."""


def open_canvas(window, project, seconds=45):
    """Opens the Factory canvas of the project and waits until it is connected to the service. A window that has
    just started opens its Welcome tab a little later and puts it in front: the canvas is then asked for again."""
    deadline = time.time() + seconds
    while True:
        window.alta("canvas", "open", "plugin:factory/factory", "--project", project)
        try:
            window.until(CONNECTED, "the canvas connects to the service", min(8, max(1, deadline - time.time())))
            return
        except AssertionError:
            if time.time() > deadline:
                raise AssertionError("waited in vain: the canvas connects to the service") from None


def remove(folder, seconds=20):
    deadline = time.time() + seconds
    while True:
        try:
            shutil.rmtree(folder)
            return
        except FileNotFoundError:
            return
        except OSError as error:
            if time.time() > deadline:
                print(f"Could not remove {folder}: {error}", file=sys.stderr)
                return
            time.sleep(1)


class Instance:
    """CodeAlta Desktop on a throwaway profile, with the Factory of this checkout and a service of its own.

    `prepare(base)` makes the project in the folder `base` and returns its path. `config` is the config.toml of the
    profile, when it needs one. `with Instance(...) as instance` gives `instance.window`, `instance.project`,
    `instance.base` and `instance.home` (the folder of the service, with its database); leaving it ends CodeAlta and the
    service and removes the folders, unless `keep`.
    """

    def __init__(self, alta, prepare, config=None, keep=False):
        self.alta, self.prepare, self.config, self.keep = alta, prepare, config, keep
        # The real path: on macOS the temporary folder is a link, and CodeAlta knows the project by where it really is.
        self.base = os.path.realpath(tempfile.mkdtemp(prefix="factory-window-"))
        self.profile, self.home = os.path.join(self.base, "profile"), os.path.join(self.base, "factory")
        self.mcp_port, self.service_port = free_port(), free_port()
        # The steps read English texts, and the window is set to English below, but the plugin and its service take their
        # language from the culture of their process, which .NET reads from LC_ALL, LC_MESSAGES and LANG: with none of
        # them, or C.UTF-8 (as jobs of CodeAlta have it), it takes the language of the system, German on a Mac set to it,
        # and so do the prompts of the runs and the answers of their agents. An English culture makes the scripts speak
        # English whatever the language of the Mac and of the shell they are started from.
        self.env = {**os.environ, "LANG": "en_US.UTF-8", "LC_ALL": "en_US.UTF-8",
                    "FACTORY_HOME": self.home, "FACTORY_PORT": str(self.service_port), "FACTORY_AUTOSTART": "1"}
        self.window = Window(self.mcp_port)
        self.project = self.desktop = self.log = None

    def __enter__(self):
        # Everything from here on is undone at the end, also after a failure before CodeAlta Desktop runs.
        try:
            self.project = self.prepare(self.base)
            if self.config:
                os.makedirs(self.profile, exist_ok=True)
                with open(os.path.join(self.profile, "config.toml"), "w") as f:
                    f.write(self.config)
            # The tool of this checkout installs the plugin and the service, as the install scripts do, on every system.
            subprocess.run(["dotnet", "run", "--project", os.path.join(ROOT, "service", "Factory.Installer"), "-c", "Release", "-v", "q", "--", "install"],
                           env={**self.env, "ALTA_PLUGINS": os.path.join(self.profile, "plugins")}, check=True, stdout=subprocess.DEVNULL)
            self.log = open(os.path.join(self.base, "alta.log"), "w")
            self.desktop = subprocess.Popen([self.alta, "--profile", self.profile, "--automated", "--mcp-port", str(self.mcp_port), self.project],
                                            env=self.env, stdout=self.log, stderr=subprocess.STDOUT, start_new_session=True)
            deadline = time.time() + 90
            last_probe = "no reply"
            while True:
                try:
                    records = self.window.alta("plugin", "list")
                    plugins = [p for record in records for p in record.get("plugins", [])]
                    last_probe = ([(p.get("id"), p.get("state")) for p in plugins]
                                  or [record.get("type") for record in records])
                    if any(p.get("id") == "factory" and p.get("state") == "running" for p in plugins):
                        break
                except OSError as error:
                    last_probe = str(error)
                if self.desktop.poll() is not None:
                    raise SystemExit(f"CodeAlta Desktop exited during startup ({self.desktop.returncode}); last plugin probe: {last_probe}")
                if time.time() > deadline:
                    raise SystemExit(f"CodeAlta Desktop did not start with the factory plugin; last plugin probe: {last_probe}")
                time.sleep(1)
            # The window keeps the language, and it opens a little after the plugin runs. The steps read English texts.
            while True:
                try:
                    self.window.alta("settings", "set", "general.language", "en")
                    break
                except RuntimeError:
                    if time.time() > deadline:
                        raise
                    time.sleep(1)
            # Its page has to draw for anything that animates to end (Window.bring_forward), away from where a person works.
            self.window.away_from_the_pointer()
            drawn = self.window.bring_forward()
            print("The window of CodeAlta draws." if drawn is not None else
                  "The window of CodeAlta does not draw: steps that read what animates will say so.", file=sys.stderr, flush=True)
            return self
        except BaseException:
            self.close()
            raise

    def __exit__(self, *_):
        self.close()

    def close(self):
        subprocess.run([self.alta, "--profile", self.profile, "--exit"], env={**self.env, "CODEALTA_AUTOMATED": "1"},
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=60)
        try:
            with open(os.path.join(self.home, "service.json")) as f:
                os.kill(json.load(f)["processId"], signal.SIGTERM)
        except (OSError, ValueError, KeyError):
            pass
        # CodeAlta Desktop and its web view hold files of the profile for a while after --exit, on Windows: the
        # folder goes once they are closed, and a folder that stays is said.
        if self.desktop is not None:
            try:
                self.desktop.wait(timeout=30)
            except subprocess.TimeoutExpired:
                pass
        if self.log is not None:
            self.log.close()
            if target := os.environ.get("FACTORY_DESKTOP_LOG"):
                try:
                    shutil.copyfile(os.path.join(self.base, "alta.log"), target)
                except OSError as error:
                    print(f"Could not retain the desktop log: {error}", file=sys.stderr)
        if not self.keep:
            remove(self.base)
