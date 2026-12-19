import os
from pathlib import Path
import runpy
from types import SimpleNamespace


def test_libre_paragraph_cache(tmp_path, monkeypatch):
    script = Path(__file__).resolve().parents[1] / "csharp/TinyHonyakuRouter/Resources/libre.py"
    monkeypatch.chdir(tmp_path)
    monkeypatch.setattr(os, "environ", os.environ.copy())
    prepare = runpy.run_path(str(script))["prepare_translation"]
    pairs = [SimpleNamespace(cached_translation=SimpleNamespace(cache={"hello": "hi"}))
             for _ in range(2)]
    env = dict(PATH_INFO="/translate", REQUEST_METHOD="POST")
    prepare(env, pairs)
    prepare(dict(env, PATH_INFO="/languages", HTTP_CACHE_CONTROL="no-cache"), pairs)
    assert all(p.cached_translation.cache == {"hello": "hi"} for p in pairs)
    prepare(dict(env, HTTP_CACHE_CONTROL="no-cache"), pairs)
    assert all(not p.cached_translation.cache for p in pairs)
