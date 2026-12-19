"""HTTP 越しに見た API の取り決め（応答の項目・状態コード・文・キャッシュ・MTranServer と Ollama の中継）。

別のポートで起動した C# 版の exe（環境変数 TINYHONYAKUROUTER_TEST_EXE。csharp\\test.bat が設定する）に、
模擬の Ollama・MTranServer をつないで確かめる。設定・キャッシュ・ホームは一時フォルダだけを使い、
利用者が使っている TinyHonyakuRouter（8766）には触れない。
もとは Python 版（削除済み）の test_api.py・test_cache.py の検査を HTTP 越しにしたもので、Python 版と C# 版の両方に流していた。"""
import json
import os
import shutil
import socket
import sqlite3
import subprocess
import tempfile
import threading
import time
import unittest
from http.client import HTTPConnection
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SHARED = ROOT / "tests" / "fixtures" / "shared"
EXE = os.environ.get("TINYHONYAKUROUTER_TEST_EXE")
if not EXE or not Path(EXE).is_file():
    raise RuntimeError("TINYHONYAKUROUTER_TEST_EXE に C# 版の TinyHonyakuRouter.exe を指定してください"
                     "（csharp\\test.bat が設定して流します）。今の値: " + repr(EXE))
MODEL = "translategemma:4b"
TITLE = "pc游戏FORTUNE ARTERIAL (命运动脉）主题曲"
CHINESE_MODEL_MISSING = ("The Chinese to Japanese model (opus-mt-zh-ja) is not downloaded. "
                         "Download it in TinyHonyakuRouter (Models)")
BAD_REQUEST = ("Specify source (en/ja/zh/auto, or a language with a Mozilla model such as es), target (en/ja) and text; "
               "engine and model go together or are both omitted")
SPANISH = "Hola, ¿cómo estás? Me gusta mucho esta canción."
SPANISH_MODEL_MISSING = ("The Spanish to English model (bergamot-es-en) is not downloaded. "
                         "Download it in TinyHonyakuRouter (Models)")


def free_port():
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        return probe.getsockname()[1]


CHROME_UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36"
EDGE_UA = CHROME_UA + " Edg/159.0.0.0"
HEADLESS_CHROME_UA = CHROME_UA.replace(" Chrome/", " HeadlessChrome/")

class Mock:
    """A small HTTP server; handler(method, path, headers, body) returns (status, object or bytes)."""

    def __init__(self, handler):
        self.requests = []
        mock = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def answer(self):
                size = int(self.headers.get("Content-Length") or 0)
                body = self.rfile.read(size) if size else b""
                mock.requests.append((self.command, self.path, dict(self.headers), body))
                status, data = handler(self.command, self.path, self.headers, body)
                raw = data if isinstance(data, bytes) else json.dumps(data).encode()
                self.send_response(status)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)

            do_GET = do_POST = answer

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.server.daemon_threads = True
        self.port = self.server.server_address[1]
        threading.Thread(target=self.server.serve_forever, kwargs={"poll_interval": 0.05}, daemon=True).start()

    def paths(self):
        return [path for _, path, _, _ in self.requests]

    def close(self):
        self.server.shutdown()
        self.server.server_close()


class Server:
    """The C# exe under test, on its own port with its own folders."""

    def __init__(self, root, env, exe=None):
        """exe: the exe to start. Defaults to TINYHONYAKUROUTER_TEST_EXE."""
        self.exe = exe or EXE
        self.port = free_port()
        self.env = {key: value for key, value in os.environ.items()
                    if not key.upper().startswith("TINYHONYAKUROUTER_")}
        self.env.update(env)
        # 画面は API の 409 でダウンロードを聞いて待つ（最大 230 秒）。試験では聞かせない
        self.env.update(TINYHONYAKUROUTER_API_DOWNLOAD_PROMPT="0")
        self.env.update(TINYHONYAKUROUTER_PORT=str(self.port), USERPROFILE=str(root / "home"),
                        TINYHONYAKUROUTER_DATA_DIR=str(root / "data"), PYTHONIOENCODING="utf-8")
        # --startup：C# 版はメイン画面を出さずに起動する（トレイと待ち受けだけ）
        self.process = subprocess.Popen([self.exe, "--startup"], env=self.env, cwd=root, stdout=subprocess.DEVNULL,
                                        stderr=subprocess.DEVNULL)
        deadline = time.monotonic() + 20
        while True:
            try:
                if self.call("/health")[0] == 200:
                    break
            except OSError:
                pass
            if self.process.poll() is not None or time.monotonic() > deadline:
                raise RuntimeError(f"server did not start (exit {self.process.poll()})")
            time.sleep(0.05)

    def raw(self, path, body=None, method=None, headers=None):
        connection = HTTPConnection("127.0.0.1", self.port, timeout=60)
        try:
            connection.request(method or ("POST" if body is not None else "GET"), path, body, headers or {})
            response = connection.getresponse()
            return response.status, dict(response.getheaders()), response.read(), response.version
        finally:
            connection.close()

    def call(self, path, payload=None, **kwargs):
        body = json.dumps(payload).encode() if payload is not None else None
        status, _, data, _ = self.raw(path, body, **kwargs)
        return status, json.loads(data)

    def stop(self):
        if self.process.poll() is None:
            subprocess.run([self.exe, "--quit"], env=self.env, timeout=30)
            try:
                self.process.wait(30)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait(10)


class Base(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.cleanup_temp, temp)
        self.root = Path(temp.name)
        (self.root / "home").mkdir()
        self.settings = self.root / "settings" / "settings.json"
        self.mtran_dir = self.root / "mtran"
        self.mtran_dir.mkdir()
        self.ollama_installed = True
        self.ollama_answer = "訳"
        self.ollama_status = 200
        self.mtran_answer = {"result": " エム訳 "}
        self.mtran_status = 200
        self.ollama = self.mock(self.handle_ollama)
        self.mtran = self.mock(self.handle_mtran)
        self.env = {"TINYHONYAKUROUTER_SETTINGS": str(self.settings),
                    "TINYHONYAKUROUTER_OLLAMA_PORT": str(self.ollama.port),
                    "TINYHONYAKUROUTER_MTRAN_URL": f"http://127.0.0.1:{self.mtran.port}",
                    "TINYHONYAKUROUTER_MTRAN_MODEL_DIR": str(self.mtran_dir),
                    "TINYHONYAKUROUTER_BERGAMOT_DIR": str(self.root / "no-bergamot"),
                    "TINYHONYAKUROUTER_UPDATE_SOURCE": "0"}  # 新しい版の確認で GitHub へ行かない
        self.server = None

    @staticmethod
    def cleanup_temp(temp):
        for _ in range(20):
            try:
                temp.cleanup()
                return
            except OSError:
                time.sleep(0.25)

    def mock(self, handler):
        mock = Mock(handler)
        self.addCleanup(mock.close)
        return mock

    def handle_ollama(self, method, path, headers, body):
        if path == "/api/tags":
            return 200, {"models": [{"name": MODEL, "size": 1, "digest": "d"}] if self.ollama_installed else []}
        if path == "/api/chat":
            if self.ollama_status != 200:
                return self.ollama_status, {"error": "broken"}
            answer = self.ollama_answer(json.loads(body)) if callable(self.ollama_answer) else self.ollama_answer
            return 200, {"message": {"role": "assistant", "content": answer}}
        return 404, {"error": "unknown"}

    def handle_mtran(self, method, path, headers, body):
        if path == "/health":
            return 200, {"status": "ok"}
        if path == "/translate":
            return self.mtran_status, self.mtran_answer
        return 404, {"error": "unknown"}

    def prepare_mtran(self, *directions):
        for direction in directions:
            folder = self.mtran_dir / direction
            folder.mkdir(exist_ok=True)
            (folder / "manifest.json").write_text("{}", encoding="utf-8")
            (folder / "model.onnx").write_bytes(b"onnx")

    def start(self, **env):
        if self.server:
            self.server.stop()
        before = (len(self.ollama.requests), len(self.mtran.requests))
        self.server = Server(self.root, dict(self.env, **env))
        self.addCleanup(self.server.stop)
        self.settle_gui(*before)
        return self.server

    def settle_gui(self, ollama_before, mtran_before):
        """The exe has its window: on start it asks its own server for /engines, which probes Ollama (and
        MTranServer). Wait for that list to finish, then forget those requests, so each test sees only the requests
        it sent."""
        deadline = time.monotonic() + 15
        while "/api/tags" not in self.ollama.paths()[ollama_before:] and time.monotonic() < deadline:
            time.sleep(0.05)
        counts = None
        while time.monotonic() < deadline:
            now = (len(self.ollama.requests), len(self.mtran.requests))
            if now == counts:
                break
            counts = now
            time.sleep(1.0)
        del self.ollama.requests[ollama_before:]
        del self.mtran.requests[mtran_before:]

    def write_settings(self, data):
        self.settings.parent.mkdir(parents=True, exist_ok=True)
        self.settings.write_text(json.dumps(data), encoding="utf-8")

    def translate(self, text="Hello", source="en", target="ja", engine="ollama", model=MODEL, **extra):
        request = {"source": source, "target": target, "text": text, **extra}
        if engine is not None:
            request.update(engine=engine, model=model)
        return self.server.call("/translate", request)

    def chats(self):
        return [json.loads(body) for _, path, _, body in self.ollama.requests if path == "/api/chat"]


class ContractTests(Base):
    """tests/test_api.py の応答の形と状態コード。"""

    def test_health_and_unknown(self):
        server = self.start()
        status, headers, body, version = server.raw("/health")
        self.assertEqual((status, body, version), (200, b'{"ok": true, "service": "tinyhonyakurouter"}', 10))
        self.assertEqual(headers["Content-Type"], "application/json; charset=utf-8")
        self.assertEqual(server.call("/nothing"), (404, {"error": "Unknown endpoint"}))
        self.assertEqual(server.call("/health?x=1"), (404, {"error": "Unknown endpoint"}))
        self.assertEqual(server.call("/engines", {"x": 1}), (404, {"error": "Unknown endpoint"}))
        self.assertEqual(server.raw("/translate", method="PUT", body=b"{}")[0], 501)

    def test_engines(self):
        server = self.start()
        status, data = server.call("/engines")
        self.assertEqual(status, 200)
        self.assertEqual(list(data), ["engines", "default", "browsers"])
        self.assertEqual(list(data["browsers"]), ["chrome", "edge"])
        # The window selects the first usable engine (ctranslate2 and builtin are missing): requests without an engine use it.
        self.assertEqual(data["default"], {"engine": "ollama", "model": MODEL})
        engines = data["engines"]
        self.assertEqual(list(engines), ["ctranslate2", "builtin", "ollama", "mtran"])
        for name, items in engines.items():
            for item in items:
                self.assertEqual(list(item), ["model", "available", "pairs", "error"], name)
        self.assertEqual([(i["model"], i["pairs"], i["available"]) for i in engines["ctranslate2"]],
                         [("opus-mt-en-ja", [["en", "ja"]], False), ("opus-mt-ja-en", [["ja", "en"]], False),
                          ("opus-mt-zh-ja", [["zh", "ja"]], False)])
        self.assertEqual({i["error"] for i in engines["ctranslate2"]}, {"CTranslate2 add-on is not installed"})
        self.assertEqual(engines["builtin"], [{"model": "bergamot-en-ja", "available": False, "pairs": [["en", "ja"]],
                                               "error": "Local Bergamot en-ja model files are missing or incomplete"}])
        self.assertEqual(engines["ollama"], [{"model": MODEL, "available": True, "pairs": [["en", "ja"], ["ja", "en"]],
                                              "error": None}])
        self.assertEqual(engines["mtran"], [{"model": "default", "available": False, "pairs": [["en", "ja"], ["ja", "en"]],
                                             "error": f"No en/ja model is prepared in {self.mtran_dir}. TinyHonyakuRouter "
                                                      "does not trigger MTranServer model downloads; prepare en_ja / ja_en "
                                                      "in MTranServer first"}])
        self.prepare_mtran("ja_en")
        self.ollama_installed = False
        engines = server.call("/engines")[1]["engines"]
        self.assertEqual((engines["mtran"][0]["available"], engines["mtran"][0]["pairs"], engines["mtran"][0]["error"]),
                         (True, [["ja", "en"]], None))
        self.assertEqual((engines["ollama"][0]["available"], engines["ollama"][0]["error"]), (False, "Model is not installed"))

    def test_auto_source_and_default_engine(self):
        server = self.start()
        status, headers, body, _ = server.raw("/translate", json.dumps(
            {"source": "auto", "target": "ja", "text": "Hello"}).encode())
        self.assertEqual(status, 200)
        self.assertEqual(body.decode("utf-8"), '{"translation": "訳", "engine": "ollama", "model": "translategemma:4b", '
                                               '"source": "en", "cached": false}')
        status, data = server.call("/translate", {"source": "auto", "target": "en", "text": "こんにちは"})
        self.assertEqual((status, data["source"], data["engine"]), (200, "ja", "ollama"))
        prompt = self.chats()[0]["messages"][0]["content"]
        self.assertEqual(prompt, "You are a professional English (en) to Japanese (ja) translator. Your goal is to "
                                 "accurately convey the meaning and nuances of the original English text while adhering "
                                 "to Japanese grammar, vocabulary, and cultural sensitivities.\nProduce only the Japanese "
                                 "translation, without any additional explanations or commentary. Please translate the "
                                 "following English text into Japanese:\n\n\nHello")
        self.assertEqual(self.chats()[0]["model"], MODEL)
        self.assertIs(self.chats()[0]["stream"], False)

    def test_window_selection_wins(self):
        self.prepare_mtran("en_ja", "ja_en")
        server = self.start()
        # Nothing saved: the window shows the first usable engine (ollama, before mtran) and requests use it.
        self.assertEqual(self.translate(engine=None)[1]["engine"], "ollama")
        self.assertEqual(server.call("/engines")[1]["default"], {"engine": "ollama", "model": MODEL})
        # The engine chosen before (saved when the user picks it): the window selects it again on start.
        self.write_settings({"default": {"engine": "mtran", "model": "default"}, "other": [1, {"x": "é"}]})
        server = self.start()
        self.assertEqual(self.translate("Hi", engine=None)[1]["engine"], "mtran")
        self.assertEqual(self.translate("こんにちは", "ja", "en", engine=None)[1]["engine"], "mtran")
        self.assertEqual(server.call("/engines")[1]["default"], {"engine": "mtran", "model": "default"})
        self.assertEqual(json.loads(self.settings.read_text(encoding="utf-8"))["other"], [1, {"x": "é"}])

    def test_choose_engine_stops_at_first_usable_engine(self):
        self.prepare_mtran("en_ja", "ja_en")
        self.start()
        # The selected engine (ollama) cannot translate any more: the order picks mtran, which answers first.
        self.ollama_installed = False
        self.assertEqual(self.translate(engine=None)[1]["engine"], "mtran")
        self.assertNotIn("/api/chat", self.ollama.paths())
        self.assertEqual(self.translate("こんにちは", "ja", "en", engine=None)[1]["engine"], "mtran")
        calls = (len(self.ollama.requests), len(self.mtran.requests))
        status, data = self.translate(TITLE, "zh", engine=None)
        # Chinese: only ctranslate2 can ever translate it, so the servers are not probed.
        self.assertEqual((status, data), (409, {"error": CHINESE_MODEL_MISSING}))
        self.assertEqual((len(self.ollama.requests), len(self.mtran.requests)), calls)

    def test_auto_same_language_returns_text(self):
        server = self.start()
        status, data = server.call("/translate", {"source": "auto", "target": "ja", "text": " 　こんにちは\n"})
        self.assertEqual((status, data), (200, {"translation": "こんにちは", "engine": None, "model": None, "source": "ja"}))
        self.assertEqual(self.ollama.requests, [])

    def test_no_engine_and_bad_requests(self):
        self.ollama_installed = False
        server = self.start()
        self.assertEqual(self.translate("x", engine=None),
                         (409, {"error": "No available engine for en to ja. Prepare an engine in TinyHonyakuRouter (see /engines)"}))
        bad = (400, {"error": BAD_REQUEST})
        for request in ({"source": "en", "target": "ja", "text": "x", "engine": "ollama"},
                        {"source": "en", "target": "ja", "text": "x", "model": MODEL},
                        {"source": "en", "target": "fr", "text": "x"}, {"source": "en", "target": "zh", "text": "x"},
                        {"source": "xx", "target": "ja", "text": "x"}, {"source": "en", "target": "ja", "text": ""},
                        {"source": "en", "target": "ja", "text": " \n"}, {"source": "en", "target": "ja", "text": "a\x00"},
                        {"source": "en", "target": "ja", "text": 5}, {"source": "en", "target": "ja"},
                        {"source": "en", "target": "ja", "text": "x", "engine": "ollama", "model": 1}, [1], "text"):
            with self.subTest(request=request):
                self.assertEqual(server.call("/translate", request), bad)
        # An empty engine skips the engine checks in the Python version and ends as an unknown engine.
        self.assertEqual(self.translate("x", engine="", model=" "), (422, {"error": "Unsupported engine or model"}))
        self.assertEqual(self.translate("x", engine=0, model=[1]), (422, {"error": "Unsupported engine or model"}))
        self.assertEqual(server.raw("/translate", b'{"source": "en", "target": "ja", "text": "\\ud800"}')[0], 400)
        self.assertEqual(server.raw("/translate", b"\xff\xfe")[2], json.dumps({"error": BAD_REQUEST}).encode())
        self.assertEqual(server.raw("/translate", b"not json")[0], 400)
        self.assertEqual(server.raw("/translate", "﻿{}".encode())[0], 400)
        self.assertEqual(server.call("/translate", None, method="POST"), (400, {"error": "Expected 1 to 65536 bytes"}))
        self.assertEqual(server.raw("/translate", b" " * 65537)[2], b'{"error": "Expected 1 to 65536 bytes"}')
        self.assertEqual(server.raw("/translate", b"{}", headers={"Content-Length": "x"})[0], 400)
        self.assertEqual(self.translate("x", "en", "en", engine=None),
                         (422, {"error": "Select different source and target languages"}))
        self.assertEqual(self.translate(TITLE, "zh", "en", engine=None), (422, {"error": "Chinese is translated only into Japanese"}))
        self.assertEqual(self.translate(TITLE, "zh", "ja")[0], 422)  # Ollama does not translate Chinese

    def test_chinese(self):
        server = self.start()
        status, data = server.call("/translate", {"source": "auto", "target": "ja", "text": TITLE})
        self.assertEqual((status, data), (409, {"error": CHINESE_MODEL_MISSING}))
        # To English, auto-detected Chinese is handled as Japanese (here Ollama translates it).
        status, data = server.call("/translate", {"source": "auto", "target": "en", "text": TITLE})
        self.assertEqual((status, data["source"], data["engine"]), (200, "ja", "ollama"))

    def test_other_languages(self):
        """英語・日本語・中国語以外：source に言語コードと auto（CLD2 で判定）。モデルは取得しない。"""
        server = self.start()
        # 書いた言語コード：〇〇語→en のモデルが無い（en→ja は Ollama があっても、1段目が無いので 409）
        self.assertEqual(self.translate(SPANISH, "es", "en", engine=None), (409, {"error": SPANISH_MODEL_MISSING}))
        self.assertEqual(self.translate(SPANISH, "es", "ja", engine=None), (409, {"error": SPANISH_MODEL_MISSING}))
        self.assertEqual(self.translate(SPANISH, "ES", "ja", engine=None), (409, {"error": SPANISH_MODEL_MISSING}))
        self.assertEqual(self.translate(SPANISH, "es", "ja"), (409, {"error": SPANISH_MODEL_MISSING}))  # Ollama は en→ja の段
        # auto：CLD2 がスペイン語と判定する
        self.assertEqual(server.call("/translate", {"source": "auto", "target": "ja", "text": SPANISH}),
                         (409, {"error": SPANISH_MODEL_MISSING}))
        # 英語の文は今までどおり en（Ollama が訳す）
        status, data = server.call("/translate", {"source": "auto", "target": "ja", "text": "The sky is blue."})
        self.assertEqual((status, data["source"], data["engine"]), (200, "en", "ollama"))
        # 判定できたがモデルの無い言語：取得を勧めず 422
        status, data = server.call("/translate", {"source": "auto", "target": "ja",
                                                  "text": "Habari yako? Ninapenda wimbo huu sana. Asante kwa kucheza ramani hii."})
        self.assertEqual(status, 422)
        self.assertIn("sw", data["error"])
        self.assertEqual(self.translate(SPANISH, "sw", "ja", engine=None), (400, {"error": BAD_REQUEST}))
        # MOD の 409：〇〇語→en と en→ja の取得案（en→ja は Ollama で用意できるので、〇〇語→en だけ）
        headers = {"X-TinyHonyakuRouter-Downloads": "en"}
        status, _, body, _ = server.raw("/translate", json.dumps({"source": "auto", "target": "ja", "text": SPANISH}).encode(),
                                        headers=headers)
        data = json.loads(body)
        self.assertEqual((status, data["error"]), (409, SPANISH_MODEL_MISSING))
        self.assertEqual([d["id"] for d in data["downloads"] if d["engine"] not in ("chrome", "edge")], ["bergamot-es-en"])
        self.assertEqual(data["downloads"][0]["engine"], "builtin")
        status, data = server.call("/download?source=es&target=en", headers=headers)
        self.assertEqual([d["id"] for d in data["downloads"] if d["engine"] not in ("chrome", "edge")], ["bergamot-es-en"])
        self.assertEqual(server.call("/download?source=xx&target=en", headers=headers)[0], 400)
        # en→ja も無ければ、まとめた取得案（〇〇語→en ＋ en→ja。並びは en→ja の取得案と同じ）
        self.ollama_installed = False
        status, data = server.call("/download?source=es&target=ja", headers=headers)
        self.assertEqual([d["id"] for d in data["downloads"] if d["engine"] not in ("chrome", "edge")], ["bergamot-es-en+builtin", "bergamot-es-en+ollama",
                                                          "bergamot-es-en+opus-mt-en-ja", "bergamot-es-en+mtran:en_ja"])
        self.assertEqual(data["downloads"][0]["model"], "bergamot-es-en + bergamot-en-ja")

    def test_engine_errors(self):
        self.ollama_installed = False
        self.start()
        self.assertEqual(self.translate(engine="nothing", model="x"), (422, {"error": "Unsupported engine or model"}))
        self.assertEqual(self.translate(engine="ollama", model="x"), (422, {"error": "Unsupported engine or model"}))
        self.assertEqual(self.translate("x", "ja", "ja", engine="ollama")[0], 422)
        self.assertEqual(self.translate(), (409, {"error": f"Model is not installed: {MODEL}"}))
        self.assertEqual(self.translate(engine="builtin", model="x"), (422, {"error": "Builtin supports bergamot-en-ja from en to ja"}))
        self.assertEqual(self.translate("こんにちは", "ja", "en", engine="builtin", model="bergamot-en-ja")[0], 422)
        self.assertEqual(self.translate(engine="builtin", model="bergamot-en-ja"),
                         (409, {"error": "Local Bergamot en-ja model files are missing or incomplete"}))
        self.assertEqual(self.translate(engine="ctranslate2", model="opus-mt-ja-en"),
                         (422, {"error": "Unsupported OPUS-MT model or direction"}))
        status, data = self.translate(engine="ctranslate2", model="opus-mt-en-ja")
        self.assertEqual(status, 409)
        self.assertEqual(data, {"error": "CTranslate2 add-on is not installed"})
        self.assertEqual(self.translate(engine="mtran", model="x"), (422, {"error": "MTranServer supports only the default model"}))
        self.assertEqual(self.translate(TITLE, "zh", "ja", engine="mtran", model="default"),
                         (422, {"error": "MTranServer supports en to ja and ja to en"}))


class OllamaTests(Base):
    def test_translation_and_failures(self):
        self.ollama_answer = "  訳\n"
        self.start()
        self.assertEqual(self.translate()[1]["translation"], "訳")
        self.ollama_status = 500
        self.assertEqual(self.translate("a"), (502, {"error": "Local Ollama translation failed"}))
        self.ollama_status = 200
        self.ollama_answer = " \n"
        self.assertEqual(self.translate("b"), (502, {"error": "Local Ollama translation failed"}))
        self.ollama_answer = 5
        self.assertEqual(self.translate("c"), (502, {"error": "Local Ollama translation failed"}))

    def test_ollama_down(self):
        self.env["TINYHONYAKUROUTER_OLLAMA_PORT"] = str(free_port())
        server = self.start()
        self.assertEqual(self.translate(), (502, {"error": "Local Ollama translation failed"}))
        entry = server.call("/engines")[1]["engines"]["ollama"][0]
        self.assertEqual((entry["available"], entry["error"]), (False, "Local Ollama is unavailable"))


class MtranTests(Base):
    def test_relay(self):
        self.prepare_mtran("en_ja")
        self.start(TINYHONYAKUROUTER_MTRAN_TOKEN="secret")
        self.assertEqual(self.translate("Hello \"é\"", engine="mtran", model="default"),
                         (200, {"translation": "エム訳", "engine": "mtran", "model": "default", "source": "en", "cached": False}))
        method, path, headers, body = self.mtran.requests[-1]
        self.assertEqual((method, path), ("POST", "/translate"))
        self.assertEqual(json.loads(body), {"from": "en", "to": "ja", "text": "Hello \"é\"", "html": False})
        self.assertEqual(headers["Authorization"], "Bearer secret")
        self.assertTrue(headers["Content-Type"].startswith("application/json"))
        self.assertNotIn("model", json.loads(body))  # a model tier would start a download

    def test_not_prepared_and_downloading(self):
        self.prepare_mtran("en_ja")
        (self.mtran_dir / "en_ja" / "model.onnx.download").write_bytes(b"x")
        self.start()
        self.assertEqual(self.translate(engine="mtran", model="default"),
                         (409, {"error": "MTranServer model en_ja is not prepared. TinyHonyakuRouter does not trigger "
                                         "downloads; prepare it in MTranServer"}))
        self.assertEqual([p for p in self.mtran.paths() if p == "/translate"], [])

    def test_errors(self):
        self.prepare_mtran("en_ja", "ja_en")
        self.start()
        for status, answer, error in (
                (401, {}, "MTranServer rejected the access token. Check TINYHONYAKUROUTER_MTRAN_TOKEN"),
                (403, {}, "MTranServer rejected the access token. Check TINYHONYAKUROUTER_MTRAN_TOKEN"),
                (500, {}, "MTranServer returned HTTP 500"),
                (200, b"not json", "MTranServer returned an unexpected response"),
                (200, b"\xff", "MTranServer returned an unexpected response"),
                (200, {"result": " "}, "MTranServer translation failed"),
                (200, {"other": 1}, "MTranServer translation failed"),
                (200, [1], "MTranServer translation failed")):
            with self.subTest(status=status, answer=answer):
                self.mtran_status, self.mtran_answer = status, answer
                self.assertEqual(self.translate(f"t{status}{answer!r}", engine="mtran", model="default"), (502, {"error": error}))

    def test_down_and_bad_url(self):
        port = free_port()
        self.env["TINYHONYAKUROUTER_MTRAN_URL"] = f"http://localhost:{port}"
        self.prepare_mtran("en_ja")
        server = self.start()
        self.assertEqual(self.translate(engine="mtran", model="default"),
                         (502, {"error": f"MTranServer is not reachable at localhost:{port}. Start it or check "
                                         "TINYHONYAKUROUTER_MTRAN_URL"}))
        self.assertEqual(server.call("/engines")[1]["engines"]["mtran"][0]["error"],
                         f"MTranServer is not reachable at localhost:{port}. Start it or check TINYHONYAKUROUTER_MTRAN_URL")
        for url in ("https://127.0.0.1:8989", "http://192.168.0.1:8989", "http://127.0.0.1:99999", "ftp://localhost"):
            with self.subTest(url=url):
                server = self.start(TINYHONYAKUROUTER_MTRAN_URL=url)
                message = "TINYHONYAKUROUTER_MTRAN_URL must be http://127.0.0.1:<port> or http://localhost:<port>"
                self.assertEqual(self.translate(engine="mtran", model="default"), (409, {"error": message}))
                self.assertEqual(server.call("/engines")[1]["engines"]["mtran"][0]["error"], message)


class CacheTests(Base):
    """tests/test_cache.py の HTTP 越しの検査。"""

    def test_second_call_skips_engine(self):
        self.prepare_mtran("en_ja", "ja_en")
        # The window selects mtran: requests without an engine use mtran and its own cache entries,
        # not the ollama translation of the same text.
        self.write_settings({"default": {"engine": "mtran", "model": "default"}})
        self.start()
        self.assertEqual(self.translate()[1]["cached"], False)
        status, second = self.translate()
        self.assertEqual((status, second), (200, {"translation": "訳", "engine": "ollama", "model": MODEL,
                                                  "source": "en", "cached": True}))
        self.assertEqual(len(self.chats()), 1)
        self.translate(engine=None)
        self.assertEqual(self.translate(engine=None)[1]["cached"], True)  # mtran: separate entry, then cached
        self.assertEqual(self.translate(engine=None, source="auto")[1], {
            "translation": "エム訳", "engine": "mtran", "model": "default", "source": "en", "cached": True})
        self.assertEqual(len([p for p in self.mtran.paths() if p == "/translate"]), 1)

    def test_cache_survives_restart_and_disabled(self):
        self.start()
        self.translate()
        self.start()  # a new process
        self.assertTrue(self.translate()[1]["cached"])
        self.write_settings({"cache": {"enabled": False, "max_mb": 50}})
        self.assertEqual((self.translate()[1]["cached"], len(self.chats())), (False, 2))
        self.translate("New")
        self.write_settings({"cache": {"enabled": True, "max_mb": 50}})
        self.assertTrue(self.translate()[1]["cached"])
        self.assertFalse(self.translate("New")[1]["cached"])

    def test_failures_are_not_stored(self):
        self.start()
        self.ollama_status = 500
        self.assertEqual(self.translate()[0], 502)
        self.ollama_status = 200
        self.ollama_answer = "   "
        self.assertEqual(self.translate()[0], 502)
        self.ollama_answer = "訳"
        self.assertEqual(self.translate()[1]["cached"], False)

    def test_dictionary_changes_cached_and_uncached_translation(self):
        self.ollama_answer = "空は青い。"
        shutil.copytree(ROOT / "tests" / "fixtures" / "dictionaries", self.settings.parent / "dictionaries")
        self.start()
        for name, expected, cached in (("01-weather.json", "空は晴れ色だ。", False), ("02-weather.json", "空は空色だ。", True),
                                       (None, "空は青い。", True)):
            with self.subTest(name=name):
                self.write_settings({"dictionary": name})
                self.assertEqual(self.translate()[1]["translation"], expected)
                self.assertEqual(self.translate()[1]["cached"], True)
        self.assertEqual(len(self.chats()), 1)

    def test_dictionary_errors(self):
        folder = self.settings.parent / "dictionaries"
        folder.mkdir(parents=True)
        (folder / "bad.json").write_text('{"a": null}', encoding="utf-8")
        self.write_settings({"dictionary": "bad.json"})
        self.start()
        status, data = self.translate()
        self.assertEqual((status, data["error"]),
                         (422, "Cannot load dictionary 'bad.json': Expected a JSON object with nonempty keys and string values"))
        self.write_settings({"dictionary": "missing.json"})
        status, data = self.translate()
        self.assertEqual(status, 422)
        self.assertTrue(data["error"].startswith("Cannot load dictionary 'missing.json': [Errno 2] No such file or directory: "), data)
        self.write_settings({"dictionary": "a|b.json"})  # a name Windows cannot open
        status, data = self.translate()
        self.assertEqual(status, 422)
        self.assertTrue(data["error"].startswith("Cannot load dictionary 'a|b.json': [Errno 22] Invalid argument: "), data)
        self.write_settings({"dictionary": "../bad.json"})  # not a dictionary name: no dictionary
        self.assertEqual(self.translate()[0], 200)

    def test_source_terms_with_ollama(self):
        folder = self.settings.parent / "dictionaries"
        folder.mkdir(parents=True)
        (folder / "a.json").write_text(json.dumps({"source_terms": {"map": "マップ", "world map": "世界マップ"}}), encoding="utf-8")
        (folder / "b.json").write_text(json.dumps({"source_terms": {"map": "地形図", "world map": "世界地形図"}}), encoding="utf-8")
        text = "map, roadmap, world map, maps, and map."

        def answer(request):
            prompt = request["messages"][0]["content"]
            if "__THR" in prompt:
                return "__THR1__、__THR0__、ロードマップ、複数の地図、それに__THR2__。"
            return "地図、ロードマップ、世界地図、複数の地図、それに地図。"
        self.ollama_answer = answer
        self.start()
        self.assertEqual(self.translate(text)[1]["translation"], "地図、ロードマップ、世界地図、複数の地図、それに地図。")
        for name, expected, cached in (("a.json", "世界マップ、マップ、ロードマップ、複数の地図、それにマップ。", False),
                                       ("b.json", "世界地形図、地形図、ロードマップ、複数の地図、それに地形図。", True),
                                       (None, "地図、ロードマップ、世界地図、複数の地図、それに地図。", True)):
            self.write_settings({"dictionary": name})
            status, result = self.translate(text, source="auto")
            self.assertEqual((status, result["translation"], result["cached"]), (200, expected, cached))
        prompt = self.chats()[1]["messages"][0]["content"]
        self.assertIn("Copy placeholders such as __THR0__ verbatim into the translated sentence, once per occurrence.\n"
                      "Please translate the following English text into Japanese:\n\n\n"
                      "__THR0__, roadmap, __THR1__, maps, and __THR2__.", prompt)
        # Markers that do not come back are an error and are not cached.
        self.write_settings({"dictionary": "a.json"})
        self.ollama_answer = "地図"
        status, data = self.translate("map")
        self.assertEqual(status, 502)
        self.ollama_answer = "__THR0__"
        self.assertEqual(self.translate("map")[1], {"translation": "マップ", "engine": "ollama", "model": MODEL,
                                                    "source": "en", "cached": False})

    def test_broken_cache_file(self):
        self.settings.parent.mkdir(parents=True)
        (self.settings.parent / "translation_cache.sqlite3").write_bytes(b"not a database" * 100)
        self.start()
        self.assertEqual(self.translate(), (200, {"translation": "訳", "engine": "ollama", "model": MODEL,
                                                  "source": "en", "cached": False}))

    def test_cache_made_by_python_is_used_and_shared(self):
        """Python 版（削除済み）が作ったキャッシュ（tests/fixtures/shared/python_cache.sqlite3）の訳を返し、
        ここで足した項目は次に起動したときにも読める。"""
        self.settings.parent.mkdir(parents=True)
        cache = self.settings.parent / "translation_cache.sqlite3"
        shutil.copyfile(SHARED / "python_cache.sqlite3", cache)
        # Python 版の opus-mt-ja-en の訳（キーは opus-mt-ja-en@7b0ff2195d9a.2）は、モデルを原本からの変換に替えたので
        # 使わない（2026-12-11）。今のモデルのキーの行を足し、追加部品が無くてもキャッシュの訳を返すことを確かめる
        with sqlite3.connect(cache) as connection:
            self.assertEqual(connection.execute("SELECT model FROM cache WHERE engine = 'ctranslate2'").fetchone(),
                             ("opus-mt-ja-en@7b0ff2195d9a.2",))
            self.start()
            self.assertEqual(self.translate("こんにちは", "ja", "en", engine="ctranslate2", model="opus-mt-ja-en"),
                             (409, {"error": "CTranslate2 add-on is not installed"}))
            self.server.stop()
            values = ("ctranslate2", "opus-mt-ja-en@e96d00966af7.2", "ja", "en", "こんにちは", "Hello!")
            connection.execute("INSERT INTO cache VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                               (*values, sum(len(v.encode("utf-8")) for v in values), time.time_ns()))
        connection.close()
        self.start()
        self.assertEqual(self.translate("Hello"), (200, {"translation": "訳", "engine": "ollama",
                                                         "model": MODEL, "source": "en", "cached": True}))
        # ctranslate2 is not installed, but a cached translation is still returned (as in the Python version).
        self.assertEqual(self.translate("こんにちは", "ja", "en", engine="ctranslate2", model="opus-mt-ja-en")[1],
                         {"translation": "Hello!", "engine": "ctranslate2", "model": "opus-mt-ja-en", "source": "ja",
                          "cached": True})
        # 辞書の原文指定（source_terms）の目印を含むキー（NUL 区切り）の訳も返す。ファイルにある Python 版の builtin の行と
        # 同じ形のキーを Ollama で足す（builtin はモデルが無いとキャッシュを見る前に 409 になるため）
        with sqlite3.connect(cache) as connection:
            engine, model, source, target, text, size = connection.execute(
                "SELECT engine, model, source, target, text, size FROM cache WHERE engine = 'builtin'").fetchone()
            self.assertEqual(text, "map\x00source-terms-v1\x00__THR0__ 😀")
            values = ("ollama", MODEL, "en", "ja", "map\x00source-terms-v1\x00__THR0__", "__THR0__です")
            connection.execute("INSERT INTO cache VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                               (*values, sum(len(v.encode("utf-8")) for v in values), time.time_ns()))
        connection.close()
        folder = self.settings.parent / "dictionaries"
        folder.mkdir()
        (folder / "t.json").write_text('{"source_terms": {"map": "マップ"}}', encoding="utf-8")
        self.write_settings({"dictionary": "t.json"})
        self.assertEqual(self.translate("map"), (200, {"translation": "マップです", "engine": "ollama", "model": MODEL,
                                                       "source": "en", "cached": True}))
        self.write_settings({})
        self.assertEqual(self.chats(), [])
        self.translate("From the server")
        self.start()
        self.assertEqual(self.translate("From the server")[1]["cached"], True)
        with sqlite3.connect(cache) as connection:
            rows = connection.execute("SELECT engine, text, translation FROM cache ORDER BY engine, text").fetchall()
        connection.close()
        self.assertIn(("ollama", "From the server", "訳"), rows)
        self.assertEqual(len(rows), 6)


class ExeTests(Base):
    """C# 版の起動：二重起動の防止（2つ目は1つ目に知らせて終わる）、使用中のポート、--quit。"""

    def run_exe(self, *args, port=None):
        env = {key: value for key, value in os.environ.items()
               if not key.upper().startswith("TINYHONYAKUROUTER_")}
        env.update(self.env)
        env.update(USERPROFILE=str(self.root / "home"), TINYHONYAKUROUTER_DATA_DIR=str(self.root / "data"))
        if port is not None:
            env["TINYHONYAKUROUTER_PORT"] = str(port)
        return subprocess.run([EXE, *args], env=env, timeout=60)

    def log(self):
        path = self.root / "data" / "TinyHonyakuRouter.log"
        return path.read_text(encoding="utf-8") if path.exists() else ""

    def test_second_launch_shows_the_first_and_exits(self):
        server = self.start()
        # 導入処理を通らない起動：辞書は「なし」と記録する
        self.assertEqual(json.loads(self.settings.read_text(encoding="utf-8")), {"dictionary": None})
        started = time.monotonic()
        self.assertEqual(self.run_exe(port=server.port).returncode, 0)
        self.assertLess(time.monotonic() - started, 10)
        deadline = time.monotonic() + 5
        while "asked to show" not in self.log() and time.monotonic() < deadline:
            time.sleep(0.1)
        self.assertIn("asked to show", self.log())
        self.assertEqual(self.run_exe("--startup", port=server.port).returncode, 0)
        self.assertEqual(self.log().count("asked to show"), 1)  # --startup does not ask for the window
        self.assertIsNone(server.process.poll())
        self.assertEqual(self.run_exe("--quit", port=server.port).returncode, 0)
        server.process.wait(30)
        self.assertEqual(self.run_exe("--quit", port=server.port).returncode, 1)  # nothing running

    def test_port_in_use(self):
        with socket.socket() as busy:
            busy.bind(("127.0.0.1", 0))
            busy.listen()
            port = busy.getsockname()[1]
            # Python 版の GUI と同じく、画面に「起動失敗」と理由を出して動き続ける（使用中のプロセスは止めない）
            env = {key: value for key, value in os.environ.items()
                   if not key.upper().startswith("TINYHONYAKUROUTER_")}
            env.update(self.env, USERPROFILE=str(self.root / "home"), TINYHONYAKUROUTER_DATA_DIR=str(self.root / "data"),
                       TINYHONYAKUROUTER_PORT=str(port))
            process = subprocess.Popen([EXE, "--startup"], env=env)
            try:
                deadline = time.monotonic() + 20
                while f"cannot listen on 127.0.0.1:{port}" not in self.log() and time.monotonic() < deadline:
                    time.sleep(0.05)
                self.assertIn(f"cannot listen on 127.0.0.1:{port}", self.log())
                time.sleep(0.5)
                self.assertIsNone(process.poll())
            finally:
                subprocess.run([EXE, "--quit"], env=env, timeout=30)
                try:
                    process.wait(30)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait(10)
            self.assertEqual(process.returncode, 0)
        self.assertEqual(self.run_exe(port="x").returncode, 3)




class LocalAlternativeTests(Base):
    def test_libretranslate_catalog_and_translate(self):
        def handle(method, path, headers, body):
            if path == "/languages":
                return 200, [{"code": "en", "targets": ["ja"]}, {"code": "ja", "targets": ["en"]},
                             {"code": "zh", "targets": ["en"]}, {"code": "unknown", "targets": ["ja"]}]
            if path == "/translate":
                return 200, {"translatedText": "ローカル翻訳"}
            return 404, {}
        libre = self.mock(handle)
        server = self.start(TINYHONYAKUROUTER_LIBRETRANSLATE_URL=f"http://127.0.0.1:{libre.port}")
        entry = server.call("/engines")[1]["engines"]["libretranslate"][0]
        self.assertEqual(entry["pairs"], [["en", "ja"], ["ja", "en"]])
        self.assertTrue(entry["available"])
        status, result = self.translate(engine="libretranslate", model="default")
        self.assertEqual((status, result["translation"]), (200, "ローカル翻訳"))
        payload = next(json.loads(body) for method, path, _, body in libre.requests if path == "/translate")
        self.assertEqual(payload, {"q": "Hello", "source": "en", "target": "ja", "format": "text"})

    def test_edge_local_bridge_is_independent(self):
        server = self.start(TINYHONYAKUROUTER_EDGE_TRANSLATION="1")
        self.assertEqual(server.raw("/chrome-translation")[0], 404)
        status, headers, body, _ = server.raw("/edge-translation")
        self.assertEqual(status, 200)
        self.assertIn(b"/edge-translation.js", body)
        self.assertIn("Edge".encode(), body)
        status, _, script, _ = server.raw("/edge-translation.js")
        self.assertEqual(status, 200)
        self.assertIn(b'const engine = "edge"', script)
        self.assertIn(b'"sr-Latn"', script)
        path = "/edge-translation/poll"
        headers = {"Origin": f"http://127.0.0.1:{server.port}", "Content-Type": "application/json",
                   "X-TinyHonyakuRouter-Browser": "edge", "User-Agent": EDGE_UA}
        request = {"worker": "0123456789abcdef0123456789abcdef", "pairs": ["fr-ja", "sw-en", "xx-ja"]}
        self.assertEqual(server.call(path, request, headers={**headers, "User-Agent": CHROME_UA})[0], 403)
        self.assertEqual(server.call(path, request, headers=headers), (200, {}))
        engines = server.call("/engines")[1]
        self.assertEqual(engines["engines"]["edge"][0]["pairs"], [["fr", "ja"], ["sw", "en"]])
        self.assertNotIn("chrome", engines["engines"])
        self.assertEqual(engines["browsers"]["edge"]["prepared"], [["fr", "ja"], ["sw", "en"]])
        self.assertTrue(engines["browsers"]["edge"]["connected"])
        # Edge accepts languages Chrome does not (Swahili); Chrome is not used for them.
        self.assertIn(self.translate("test", "sw", "ja", engine="chrome", model="default")[0], (400, 409))
        self.assertEqual(self.translate("test", "xx", "ja", engine="edge", model="default")[0], 400)
        replies = []
        client = threading.Thread(target=lambda: replies.append(
            self.translate("Bonjour", "fr", "ja", engine="edge", model="default")), daemon=True)
        client.start()
        deadline = time.monotonic() + 8
        while True:
            _, job = server.call(path, request, headers=headers)
            if job.get("id"):
                break
            self.assertLess(time.monotonic(), deadline, "Edge received no job")
            time.sleep(0.05)
        self.assertEqual((job["source"], job["target"], job["text"]), ("fr", "ja", "Bonjour"))
        self.assertEqual(server.call(path, dict(request, job=job["id"], answer="こんにちは"), headers=headers), (200, {}))
        client.join(8)
        self.assertEqual((replies[0][0], replies[0][1]["translation"], replies[0][1]["engine"]), (200, "こんにちは", "edge"))
        # A failure in Edge is reported with Edge's reason instead of a bare "failed".
        client = threading.Thread(target=lambda: replies.append(
            self.translate("Salut", "fr", "ja", engine="edge", model="default")), daemon=True)
        client.start()
        deadline = time.monotonic() + 8
        while True:
            _, job = server.call(path, request, headers=headers)
            if job.get("id"):
                break
            self.assertLess(time.monotonic(), deadline, "Edge received no second job")
            time.sleep(0.05)
        reason = "NotAllowedError: Requires a user gesture"
        self.assertEqual(server.call(path, dict(request, job=job["id"], error=reason), headers=headers), (200, {}))
        client.join(8)
        self.assertEqual(replies[1][0], 502)
        self.assertIn(reason, replies[1][1]["error"])

    def test_chrome_local_bridge_round_trip_and_origin(self):
        server = self.start(TINYHONYAKUROUTER_CHROME_TRANSLATION="1")
        status, headers, body, _ = server.raw("/chrome-translation")
        self.assertEqual(status, 200)
        self.assertIn(b"/chrome-translation.js", body)
        self.assertIn(b"Chrome", body)
        self.assertIn("frame-ancestors 'none'", headers["Content-Security-Policy"])
        self.assertEqual(server.raw("/chrome-translation", headers={"Host": "other.example"})[0], 403)
        worker = "0123456789abcdef0123456789abcdef"
        path = "/chrome-translation/poll"
        headers = {"Origin": f"http://127.0.0.1:{server.port}", "Content-Type": "application/json",
                   "X-TinyHonyakuRouter-Browser": "chrome", "User-Agent": CHROME_UA}
        request = {"worker": worker, "pairs": ["en-ja"]}
        self.assertEqual(server.call(path, request, headers={**headers, "Origin": "https://other.example"})[0], 403)
        # The Chrome page opened in Edge (or with another browser's header) must not act as Chrome.
        self.assertEqual(server.call(path, request, headers={**headers, "User-Agent": EDGE_UA})[0], 403)
        self.assertEqual(server.call(path, request, headers={**headers, "X-TinyHonyakuRouter-Browser": "edge"})[0], 403)
        # The app starts Chrome headless in the background; its user agent says HeadlessChrome.
        headless = {**headers, "User-Agent": HEADLESS_CHROME_UA}
        self.assertEqual(server.call(path, {"worker": "2" * 32, "pairs": []}, headers=headless), (200, {}))
        self.assertEqual(server.call(path, {"worker": "2" * 32, "disconnect": True}, headers=headless), (200, {}))
        self.assertEqual(server.call(path, request, headers=headers), (200, {}))
        self.assertTrue(server.call("/engines")[1]["engines"]["chrome"][0]["available"])
        sources = "en ja zh-Hans zh-Hant ko ar bg bn cs da de el es fi fr he hi hr hu id it kn lt mr nl nb pl pt ro ru sk sl sv ta te th tr uk vi".split()
        expected = [[s, t] for s in sources for t in ("ja", "en") if s != t]
        def chrome(source, target):
            return self.translate("test", source, target, engine="chrome", model="default")
        for code in sources + ["zh", "no"]:
            if code != "en":
                self.assertEqual(chrome(code, "en")[0], 409, code)
        self.assertEqual(chrome("ko", "fr")[0], 400)
        self.assertEqual(chrome("xx", "ja")[0], 400)
        self.assertEqual(chrome("ja", "ja")[0], 422)
        all_pairs = ["-".join(p) for p in expected] + ["en-en", "xx-ja", "ko-fr"]
        server.call(path, dict(request, pairs=all_pairs), headers=headers)
        self.assertEqual(server.call("/engines")[1]["engines"]["chrome"][0]["pairs"], expected)
        server.call(path, request, headers=headers)
        self.assertEqual(chrome("zh-Hant", "ja")[0], 409)
        replies = []
        client = threading.Thread(target=lambda: replies.append(self.translate(engine="chrome", model="default")), daemon=True)
        client.start()
        deadline = time.monotonic() + 8
        while True:
            _, job = server.call(path, request, headers=headers)
            if job.get("id"):
                break
            self.assertLess(time.monotonic(), deadline, "Chrome received no job")
            time.sleep(0.05)
        self.assertEqual((job["source"], job["target"], job["text"]), ("en", "ja", "Hello"))
        self.assertEqual(server.call(path, request, headers=headers), (200, {}))
        reply = dict(request, job=job["id"], answer="ブラウザー翻訳")
        self.assertEqual(server.call(path, reply, headers=headers), (200, {}))
        client.join(8)
        self.assertEqual(server.call(path, {"worker": worker, "disconnect": True}, headers=headers), (200, {}))
        replacement = dict(request, worker="1" * 32)
        self.assertEqual(server.call(path, replacement, headers=headers), (200, {}))
        self.assertEqual((replies[0][0], replies[0][1]["translation"]), (200, "ブラウザー翻訳"))


if __name__ == "__main__":
    unittest.main()
