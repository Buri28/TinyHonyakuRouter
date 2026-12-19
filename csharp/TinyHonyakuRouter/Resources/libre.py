"""Private CPython 3.12 x64. Only install and model may access the network."""
import ctypes
import hashlib
import os
from pathlib import Path
import shutil
import importlib
import socket
import socketserver
import tempfile
import sys
import tarfile
import threading
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor

ROOT = Path.cwd()
MODELS = ROOT / "models"
for key in list(os.environ):
    if key.startswith(("ARGOS_", "LT_", "SNAP", "PROMETHEUS_")):
        del os.environ[key]
for key in ("USERPROFILE", "HOME", "LOCALAPPDATA", "APPDATA", "XDG_CACHE_HOME",
            "XDG_CONFIG_HOME", "XDG_DATA_HOME", "TMP", "TEMP"):
    os.environ[key] = str(ROOT)
os.environ["ARGOS_PACKAGES_DIR"] = str(MODELS)
os.environ["ARGOS_MODEL_PROVIDER"] = "OPENNMT"
os.environ["ARGOS_CHUNK_TYPE"] = "MINISBD"
MODELS.mkdir(exist_ok=True)


def check_cancel():
    if ticket and not (ROOT / ticket).is_file():
        raise InterruptedError("Download cancelled")


ticket = None


def fetch(url, path, size=0, digest=None, progress=False):
    req = urllib.request.Request(url, headers={"User-Agent": "TinyHonyakuRouter/1.0"})
    sha = hashlib.sha256()
    count = 0
    with urllib.request.urlopen(req, timeout=60) as response, path.open("wb") as output:
        if not response.url.startswith("https://"):
            raise ValueError("HTTPS required")
        total = int(response.headers.get("Content-Length", size))
        while block := response.read(1024 * 1024):
            check_cancel()
            output.write(block)
            sha.update(block)
            count += len(block)
            if progress:
                print("download", count, total, flush=True)
    if (size and count != size) or (total and count != total) or (digest and sha.hexdigest() != digest):
        raise ValueError("Download verification failed: " + path.name)


def install():
    # The three pure-Python source archives need no setup.py execution.
    rows = (ROOT / "libre.lock").read_text().splitlines()
    staging = ROOT / "downloads"
    staging.mkdir()
    site = ROOT / "packages"
    site.mkdir()

    def download(row):
        url, sha, size = row.split()
        path = staging / url.rsplit("/", 1)[1]
        fetch(url, path, int(size), sha)
        return path

    with ThreadPoolExecutor(4) as pool:
        for i, path in enumerate(pool.map(download, rows), 1):
            print("install", i, len(rows), path.name.split("-")[0], flush=True)
            if path.suffix == ".whl":
                with zipfile.ZipFile(path) as wheel:
                    wheel.extractall(site)
                for folder in site.glob("*.data/*lib"):
                    shutil.copytree(folder, site, dirs_exist_ok=True)
                    shutil.rmtree(folder)
            else:
                with tarfile.open(path) as archive:
                    archive.extractall(staging, filter="data")
                source = staging / path.name.removesuffix(".tar.gz")
                name = path.name.rsplit("-", 1)[0].replace("-", "_")
                if name == "flask_swagger":
                    name += ".py"
                shutil.move(source / name, site / name)
                for item in source.glob("LICENSE*"):
                    shutil.copy(item, site / (name + "-" + item.name))
            path.unlink()
    shutil.rmtree(staging)


def model(pair, filename, size, permit=None):
    global ticket
    ticket = permit
    check_cancel()
    from argostranslate.package import Package
    from argostranslate.sbd import MiniSBDSentencizer
    from minisbd import models

    tmp = Path(tempfile.mkdtemp(dir=ROOT))
    try:
        path = tmp / "download.zip"
        fetch("https://argos-net.com/v1/" + filename, path, int(size), progress=True)
        print("extract", flush=True)
        with zipfile.ZipFile(path) as archive:
            if sum(i.file_size for i in archive.infolist()) > 1024 ** 3:
                raise ValueError("Model too large")
            archive.extractall(tmp)
        folder, = [p.parent for p in tmp.glob("*/metadata.json")]
        pkg = Package(folder)
        if pair != f"{pkg.from_code}-{pkg.to_code}" or not (folder / "model/model.bin").is_file():
            raise ValueError("Unexpected model")
        lang = MiniSBDSentencizer(pkg).lang
        if lang in models.MODELS:
            target = folder / "minisbd"
            target.mkdir(exist_ok=True)
            fetch(models.REPO_URL + models.MODELS[lang], target / models.MODELS[lang])
        inventory(folder, ".router")
        check_cancel()
        folder.rename(MODELS / pair)
    finally:
        shutil.rmtree(tmp)


def inventory(folder, name):
    files = [str(p.relative_to(folder)) for p in folder.rglob("*") if p.is_file()]
    (folder / name).write_text("\n".join(files), encoding="utf8")


def offline(event, args):
    if event == "socket.getaddrinfo" and args[0] == "127.0.0.1":
        return
    if event in ("socket.connect", "socket.getaddrinfo", "urllib.Request"):
        raise PermissionError("Offline translation")


def prepare_translation(env, installed):
    if (env["PATH_INFO"] == "/translate" and env["REQUEST_METHOD"] == "POST"
            and env.get("HTTP_CACHE_CONTROL") == "no-cache"):
        for pair in installed:
            pair.cached_translation.cache.clear()


def serve(token, parent):
    # Publish the port only after an exclusive loopback bind and application init.
    from werkzeug.serving import BaseWSGIServer, WSGIRequestHandler
    from libretranslate import init
    from libretranslate.app import create_app
    from libretranslate.main import get_parser
    from argostranslate import package, translate

    # Upstream boot installs ALL models even when one model is already present.
    init.boot = lambda *args, **kwargs: None
    # A deleted model may have left a directory containing user files.
    managed = [package.Package(p) for p in MODELS.iterdir()
               if p.is_dir() and not p.is_junction() and not p.is_symlink()
               and (p / ".router").is_file() and (p / "metadata.json").is_file()]
    package.get_installed_packages = lambda: managed
    app = create_app(get_parser().parse_args(["--disable-files-translation"]))

    def local(env, respond):
        if (env.get("HTTP_AUTHORIZATION") == "Bearer " + token and
                env["PATH_INFO"] in ("/languages", "/translate")):
            # BaseWSGIServer handles one request at a time, including inference.
            prepare_translation(env, translate.installed_translates)
            return app(env, respond)
        respond("403 Forbidden", [])
        return [b""]

    class Quiet(WSGIRequestHandler):
        timeout = 5

        def log(self, *args):
            pass

    class PrivateServer(BaseWSGIServer):
        allow_reuse_address = False

        def server_bind(self):
            self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            socketserver.TCPServer.server_bind(self)
            self.server_name, self.server_port = self.server_address

    with PrivateServer("127.0.0.1", 0, local, handler=Quiet) as server:
        server.timeout = 0.25
        ready = ROOT / (token + ".ready")
        stop = ROOT / (token + ".stop")
        sys.stderr = open(os.devnull, "w")
        ready.write_text(str(server.server_port))
        try:
            while not stop.exists() and not parent.is_set():
                server.handle_request()
        finally:
            ready.unlink(missing_ok=True)
            stop.unlink(missing_ok=True)


def watch(pid, event):
    kernel = ctypes.WinDLL("kernel32")
    kernel.OpenProcess.restype = ctypes.c_void_p
    while True:
        handle = kernel.OpenProcess(0x100000, False, pid)
        if handle:
            kernel.WaitForSingleObject(ctypes.c_void_p(handle), -1)
            kernel.CloseHandle(ctypes.c_void_p(handle))
        if action != "serve":
            break
        # Auto-stop may be turned back on from a later Router process.
        while (ROOT / "keep").exists():
            if finished.wait(0.5):
                return
        try:
            current = int((ROOT / "parent").read_text())
        except (ValueError, OSError):
            break
        if current == pid:
            break
        pid = current
    event.set()
    if not finished.wait(5):
        os._exit(1)


if __name__ == "__main__":
    action, pid, *args = sys.argv[1:]
    parent = threading.Event()
    finished = threading.Event()
    threading.Thread(target=watch, args=(int(pid), parent), daemon=True).start()
    if action == "install":
        install()
        importlib.invalidate_caches()
    if action == "model":
        model(*args)
    else:
        sys.addaudithook(offline)
        if action == "serve":
            sys.stderr = open("startup.log", "w", encoding="utf8")
        import libretranslate.app
        import onnxruntime
        if action == "serve":
            serve(args[0], parent)
        elif action == "install":
            inventory(ROOT, ".files")
    finished.set()
