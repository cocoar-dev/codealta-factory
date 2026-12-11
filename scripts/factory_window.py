"""A CodeAlta Desktop of its own, with the Factory of this checkout: what the smoke test of the canvas and the pictures
of the docs share.

`Instance` installs the plugin and the service of this checkout into a throwaway CodeAlta profile and starts CodeAlta
Desktop on it, beside the one a person uses. Nothing of ~/.alta is used: the profile, the service folder and the ports
are its own, and all of it is removed at the end (unless it is kept). `Window` talks to the MCP server of that window:
its tools, a script in its page, and alta commands.
"""
import base64, json, os, shutil, signal, socket, subprocess, sys, tempfile, time, urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def free_port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


class Window:
    """The MCP server of the CodeAlta window: its tools, a script in its page, and alta commands."""

    def __init__(self, port):
        self.url = f"http://127.0.0.1:{port}/mcp"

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
        while time.time() < deadline:
            try:
                if self.eval(function):
                    return True
            except (RuntimeError, OSError, ValueError):
                pass
            time.sleep(0.5)
        raise AssertionError("waited in vain: " + what)

    def picture(self):
        """The page as it shows now, as the bytes of a PNG."""
        image = next(b for b in self.result("take_screenshot").get("content", []) if b.get("type") == "image")
        return base64.b64decode(image["data"])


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
        self.env = {**os.environ, "FACTORY_HOME": self.home, "FACTORY_PORT": str(self.service_port), "FACTORY_AUTOSTART": "1"}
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
            while True:
                try:
                    if any(p.get("id") == "factory" and p.get("state") == "running"
                           for record in self.window.alta("plugin", "list") for p in record.get("plugins", [])):
                        break
                except OSError:
                    pass
                if time.time() > deadline:
                    raise SystemExit("CodeAlta Desktop did not start with the factory plugin; see " + os.path.join(self.base, "alta.log"))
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
        if not self.keep:
            remove(self.base)
