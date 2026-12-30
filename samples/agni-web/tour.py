"""A short loopback visit. Only the invented identities from quickstart are used."""
from contextlib import contextmanager, nullcontext
from datetime import date
from http.client import HTTPConnection
import json
import os
import re
import signal
import subprocess
import threading
import time

from build import SWITCH, WATCH


@contextmanager
def process(folder, *args, quiet=False):
    options = {"creationflags": subprocess.CREATE_NEW_PROCESS_GROUP} if os.name == "nt" else {"start_new_session": True}
    with subprocess.Popen(["dotnet", *args], cwd=folder, stdin=subprocess.DEVNULL,
                          stdout=subprocess.DEVNULL if quiet else subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
                          encoding="utf-8", errors="replace", **options) as child:
        try:
            yield child
        finally:
            if child.poll() is None:
                try:
                    child.send_signal(signal.CTRL_BREAK_EVENT if os.name == "nt" else signal.SIGTERM)
                    child.wait(timeout=25)
                except (OSError, subprocess.TimeoutExpired):
                    child.kill()
                    child.wait(timeout=10)


def start(child):
    ready = threading.Event()
    keys = {}
    port = None

    def collect():
        nonlocal port
        for line in child.stdout:
            if match := re.search(r"http://localhost:([0-9]{1,5})/catalog\b", line):
                port = int(match[1])
            if match := re.fullmatch(r"Key of (ann|ben): ([0-9a-fA-F]{64})", line.strip()):
                keys[match[1]] = match[2]
            if port and len(keys) == 2:
                ready.set()
        ready.set()

    threading.Thread(target=collect, daemon=True).start()
    if not ready.wait(40) or not port or len(keys) != 2 or child.poll() is not None:
        raise RuntimeError("The shop could not start. Check loopback access and quickstart/web.settings.")
    return port, keys


def tool(folder, executable, *args):
    result = subprocess.run(["dotnet", executable, *args], cwd=folder, timeout=30,
                            capture_output=True, text=True, encoding="utf-8")
    if args == ("alarms",) and result.returncode == 1 and result.stdout.startswith("No saved alarms."):
        return "No saved alarms."
    if result.returncode:
        raise RuntimeError(f"{executable.stem} {args[0]} returned {result.returncode}.")
    return result.stdout.strip()


class Shop:
    def __init__(self, folder, port, keys):
        self.folder = folder
        self.port = port
        self.keys = keys
        self.requests = []
        self.reports = {}

    def send(self, method, path, who, quantity):
        headers = {}
        if who:
            headers["Authorization"] = "Bearer " + self.keys[who]
        body = None
        if quantity is not None:
            headers["Content-Type"] = "application/json"
            body = json.dumps({"contact": "Demo customer", "units": quantity})
        client = HTTPConnection("localhost", self.port, timeout=10)
        try:
            client.request(method, path, body, headers)
            reply = client.getresponse()
            data = reply.read(8192)
            number = reply.getheader("X-Request-Number", "")
            return reply.status, data, number
        finally:
            client.close()

    def visit(self, title, method, path, expected, who="", units=None, answer=None, changing=False):
        until = time.monotonic() + (6 if changing else 0)
        while True:
            status, data, number = self.send(method, path, who, units)
            if status == expected or time.monotonic() >= until:
                break
            time.sleep(0.25)
        label = f"{method} {path}"
        if status != expected:
            raise RuntimeError(f"{label} expected HTTP {expected}, received {status}.")
        if (answer is not None and json.loads(data) != answer) or (method == "HEAD" and data):
            raise RuntimeError(f"{label} returned a different answer than expected.")
        if not re.fullmatch(r"[A-Z0-9]{4}-[A-Z0-9]{4}", number):
            raise RuntimeError(f"{label} did not return a request number.")
        person = who.title() or "Visitor"
        print(f"  {status}   {number}   {person:<8} {label:<15} {title}", flush=True)
        self.requests.append((title, person, label, status, number))
        return number

    def switch(self, enabled):
        tool(self.folder, SWITCH, "switch", "read-only", "on" if enabled else "off",
             "--why", "Local shop demonstration")
        time.sleep(0.8)

    def pause(self):
        try:
            self.switch(True)
            self.visit("Read-only mode pauses quotes", "POST", "/quote", 503, "ben", 2, changing=True)
            self.visit("Reading still works", "GET", "/catalog", 200, answer=ITEM)
        finally:
            self.switch(False)
        self.visit("Quotes resume", "POST", "/quote", 200, "ben", 2, {"total": 24}, changing=True)

    def watch(self, command, show=False):
        result = tool(self.folder, WATCH, *command.split())
        if not result or any(key in result for key in self.keys.values()) or "Demo customer" in result:
            raise RuntimeError("Watch returned an empty or unexpected report.")
        if command.startswith("incident "):
            result = "\n".join(result.splitlines()[:8])
        result = result.replace("127.0.0.1", "localhost").replace("::1", "localhost")
        self.reports[command] = result
        print(f"  agniwatch {command}\n{result if show else '    ' + result.splitlines()[0]}", flush=True)
        return result

    def run(self):
        print("\nShop · HTTP status and request number")
        self.visit("Site is ready", "GET", "/health", 200, answer={"healthy": True})
        self.visit("Public item", "GET", "/catalog", 200, answer=ITEM)
        self.visit("Headers only", "HEAD", "/catalog", 200)
        self.visit("Sign-in required", "POST", "/quote", 401, units=2)
        self.visit("Two notebooks cost 24", "POST", "/quote", 200, "ben", 2, {"total": 24})
        self.visit("Limit is five", "POST", "/quote", 422, "ben", 6)
        denied = self.visit("Sales cannot see stock", "GET", "/stock", 403, "ben")
        self.visit("Warehouse can see 42 units", "GET", "/stock", 200, "ann", answer={"units": 42})
        self.visit("Unknown address", "GET", "/missing", 404)
        self.visit("Read access only", "POST", "/catalog", 405)
        self.pause()
        print("\nAgni.Watch · Evidence from this run")
        time.sleep(2.2)
        evidence = self.watch("number " + denied, True)
        if not all(field in evidence for field in ("Request " + denied, "GET /stock", "person 2",
                                                    "403, after", "the role is missing")):
            raise RuntimeError("Watch could not confirm the stock refusal.")
        self.snapshot()
        return denied

    def snapshot(self):
        for command in ("now", "addresses", "parts", "refused", "person 2", "slow", "alarms",
                        "incident " + date.today().isoformat(), "month", "check"):
            self.watch(command)

    def explore(self, denied):
        print(f"\nOpen http://localhost:{self.port}/catalog in your browser.")
        while len(self.requests) < 100:
            print("\n1  Try stock as Ben     2  Try stock as Ann    3  Pause and resume quotes")
            print("4  Trace Ben's refusal  5  Show refusals       6  Inspect addresses")
            print("7  Live snapshot        8  Check the log       9  Show alarms     Enter  Finish")
            choice = input("> ").strip()
            if not choice:
                break
            if choice == "1":
                denied = self.visit("Sales cannot see stock", "GET", "/stock", 403, "ben")
                time.sleep(2.2)
            elif choice == "2":
                self.visit("Warehouse", "GET", "/stock", 200, "ann", answer={"units": 42})
            elif choice == "3":
                self.pause()
            elif choice in ("4", "5", "6", "7", "8", "9"):
                self.watch(("number " + denied, "refused", "addresses", "now", "check", "alarms")[int(choice) - 4], True)


ITEM = {"name": "Notebook", "available": True}


def tour(folder, interactive, monitor_alarms):
    with process(folder, "bin/Example.dll") as site:
        shop = Shop(folder, *start(site))
        watcher = process(folder, WATCH, "watch", quiet=True) if monitor_alarms else nullcontext()
        with watcher as monitor:
            denied = shop.run()
            if interactive:
                shop.explore(denied)
                time.sleep(2.2)
                shop.snapshot()
            if monitor is not None and monitor.poll() is not None:
                raise RuntimeError("The alarm watcher stopped early.")
        shop.keys.clear()
    return shop.requests, shop.reports
