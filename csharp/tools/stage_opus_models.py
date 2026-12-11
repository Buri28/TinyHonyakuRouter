"""Prepare the release's separate OPUS-MT model files (the distribution source of the C# add-on).

    python csharp/tools/stage_opus_models.py <output>            # download, convert and check the 3 models
    python csharp/tools/stage_opus_models.py <output> --check    # only check the files already in <output>

Each model goes to <output>/<model>. All three are the University of Helsinki Marian releases
(CC BY 4.0): the zip is downloaded and checked, the model, vocabularies and SentencePiece files are taken out
and checked, converted to an int8 CTranslate2 model, and every converted file is checked. The
sizes and sha256 of the final files are those of csharp/TinyHonyakuRouter/Resources/tables.json,
the table the C# app checks downloads against. Files that already match are not downloaded again.

Needs Python 3.12 with ctranslate2 4.9.2, sentencepiece 0.2.3, numpy 2.5.5 and pyyaml 6.0.4 (the
converted files are the same on every run only with these versions).
"""

import argparse
import hashlib
import json
import shutil
import tempfile
import zipfile
from importlib.metadata import version
from pathlib import Path
from urllib.request import urlopen

ROOT = Path(__file__).resolve().parents[2]
TABLES = ROOT / "csharp" / "TinyHonyakuRouter" / "Resources" / "tables.json"
CHUNK = 1 << 20

# Where each model comes from (the sizes and sha256 of the final files are in TABLES).
SOURCES = {
    # English -> Japanese: the Tatoeba release eng-jpn opus-2021-02-18 (the same model as
    # Helsinki-NLP/opus-tatoeba-en-ja). One vocabulary shared by both languages (Marian YAML).
    "opus-mt-en-ja": {
        "url": "https://object.pouta.csc.fi/Tatoeba-MT-models/eng-jpn/opus-2021-02-18.zip",
        "archive": {
            "size": 289140267,
            "sha256": "921cbab703a5ed7b2df1c35b72c0e260aefca698ce2bd6c077833f8dd2af8fce",
            "model": ("opus.spm32k-spm32k.transformer.model1.npz.best-perplexity.npz",
                      309987327, "7137a132bf315c3131b5a5c8f841a2fe215a72c59691c8ea6ebde520ab432b2d"),
            "vocabs": (("opus.spm32k-spm32k.vocab.yml", 1106577,
                        "b6e4d2dae9b855bf875e11043b58ede50ac57595d41e2756fa506ba6963ce4ea"),),
            "copy": ("source.spm", "target.spm"),
        },
    },
    # Japanese -> English: the OPUS-MT release ja-en opus-2019-12-18 (the same model as
    # Helsinki-NLP/opus-mt-ja-en). One vocabulary shared by both languages (Marian YAML).
    "opus-mt-ja-en": {
        "url": "https://object.pouta.csc.fi/OPUS-MT-models/ja-en/opus-2019-12-18.zip",
        "archive": {
            "size": 280569863,
            "sha256": "64cba8697989961ff02bda5834b978345f72635b172f03b55eb4b9464004ced9",
            "model": ("opus.spm32k-spm32k.transformer-align.model1.npz.best-perplexity.npz",
                      301194505, "f414b7607db0e57034809016a1a4fd3c22f880c893e30bf9eff708471c48a372"),
            "vocabs": (("opus.spm32k-spm32k.vocab.yml", 995463,
                        "c14f2c3771c497c3721adac387e3fe8c4e6c36fcce4ad886e2a7035e04531533"),),
            "copy": ("source.spm", "target.spm"),
        },
    },
    # Chinese -> Japanese. The Hugging Face copy (Helsinki-NLP/opus-mt-tc-big-zh-ja) maps both
    # languages onto the Japanese vocabulary and translates Chinese into "⁇", so the original Marian
    # release with separate (plain, one token per line) vocabularies is converted.
    "opus-mt-zh-ja": {
        "url": "https://object.pouta.csc.fi/Tatoeba-MT-models/zho-jpn/opusTCv20210807-sepvoc_transformer-big_2022-07-28.zip",
        "archive": {
            "size": 776428705,
            "sha256": "bee6b96f9ab1abe50808374d926c2211798a2437ed684d700fc37f5da4d7d1da",
            "model": ("opusTCv20210807-sepvoc.spm32k-spm32k.transformer-big.model1.npz.best-perplexity.npz",
                      836682990, "b840f71f07ae92395041d6c42ad280c7938ffaa670f85d388ad71c3514991eca"),
            "vocabs": (("opusTCv20210807-sepvoc.spm32k-spm32k.src.vocab", 225698,
                        "50b5d807cea99c729858f9b00eb3c61fc7544765b073320a344bb7332036093e"),
                       ("opusTCv20210807-sepvoc.spm32k-spm32k.trg.vocab", 308717,
                        "dffcacc76a7f5a54ec23e9c7606cb86380b762926e71b46d480fed020fd9d511")),
            "copy": ("source.spm", "target.spm"),
        },
    },
}


def model_files():
    """{model: {file name: (size, sha256)}} from the C# app's table."""
    tables = json.loads(TABLES.read_text(encoding="utf-8"))
    return {entry["model"]: {name: (value[0], value[1]) for name, value in entry["files"].items()}
            for entry in tables["opus_models"]}


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(CHUNK), b""):
            digest.update(chunk)
    return digest.hexdigest()


def matches(path, size, digest):
    return path.is_file() and path.stat().st_size == size and sha256(path) == digest


def ready(folder, files):
    return all(matches(folder / name, size, digest) for name, (size, digest) in files.items())


def download(url, path, size, digest):
    """Download url to path, checking the size and sha256 while reading."""
    hasher = hashlib.sha256()
    done = 0
    with urlopen(url, timeout=60) as response, path.open("wb") as output:
        for chunk in iter(lambda: response.read(CHUNK), b""):
            done += len(chunk)
            if done > size:
                raise RuntimeError(f"{url}: larger than {size} bytes")
            hasher.update(chunk)
            output.write(chunk)
    if done != size or hasher.hexdigest() != digest:
        raise RuntimeError(f"{url}: size or sha256 differs")


def convert_marian(model, vocabs, output):
    """Convert a Marian model (.npz) to an int8 CTranslate2 model in output. Vocabularies are
    Marian YAML (.yml) or plain (one token per line). CTranslate2's converter reads only YAML, so
    plain ones use another reader during the conversion."""
    from ctranslate2.converters import marian

    def plain_vocab(path):
        with open(path, encoding="utf-8", newline="") as stream:
            tokens = stream.read().split("\n")
        if tokens and tokens[-1] == "":
            tokens.pop()
        return tokens

    original = marian.load_vocab
    marian.load_vocab = lambda path: (original if str(path).endswith(".yml") else plain_vocab)(path)
    paths = [str(path) for path in vocabs]
    try:
        # A single vocabulary is shared by the source and the target (opus-mt-en-ja, opus-mt-ja-en).
        marian.MarianConverter(str(model), paths * 2 if len(paths) == 1 else paths).convert(
            str(output), quantization="int8", force=True)
    finally:
        marian.load_vocab = original


def fetch_archive(model, source, folder, files):
    archive = source["archive"]
    folder.parent.mkdir(parents=True, exist_ok=True)
    # Work folders left by an interrupted run (zh-ja needs about 1.6 GB).
    for leftover in folder.parent.glob(f".{model}.*.work"):
        shutil.rmtree(leftover, ignore_errors=True)
    work = Path(tempfile.mkdtemp(prefix=f".{model}.", suffix=".work", dir=folder.parent))
    try:
        packed = work / "release.zip"
        download(source["url"], packed, archive["size"], archive["sha256"])
        members = [archive["model"], *archive["vocabs"]]
        with zipfile.ZipFile(packed) as bundle:
            for name in [name for name, _, _ in members] + list(archive["copy"]):
                with bundle.open(name) as data, (work / name).open("wb") as target:
                    shutil.copyfileobj(data, target, CHUNK)
        packed.unlink()
        for name, size, digest in members:
            if not matches(work / name, size, digest):
                raise RuntimeError(f"{model}: {name} differs from the release")
        converted = work / "ct2"
        convert_marian(work / archive["model"][0], [work / name for name, _, _ in archive["vocabs"]], converted)
        for name in archive["copy"]:
            shutil.copyfile(work / name, converted / name)
        for name, (size, digest) in files.items():
            if not matches(converted / name, size, digest):
                raise RuntimeError(f"{model}: the converted {name} differs from tables.json")
        folder.mkdir(parents=True, exist_ok=True)
        for name in files:
            (converted / name).replace(folder / name)
    finally:
        shutil.rmtree(work, ignore_errors=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("output", type=Path, help="Staging directory for the OPUS-MT distribution source")
    parser.add_argument("--check", action="store_true", help="Only check the model files already in output")
    args = parser.parse_args()
    output = args.output.resolve()
    tables = model_files()
    if set(tables) != set(SOURCES):
        raise RuntimeError(f"tables.json has {sorted(tables)}; this tool knows {sorted(SOURCES)}")
    if not args.check:
        for name, expected in (("ctranslate2", "4.9.2"), ("sentencepiece", "0.2.3"),
                               ("numpy", "2.5.5"), ("pyyaml", "6.0.4")):
            actual = version(name)
            if actual != expected:
                raise RuntimeError(f"{name} {expected} required; found {actual}")
    failed = []
    for model, files in tables.items():
        folder = output / model
        if not args.check and not ready(folder, files):
            print(f"Preparing {model}", flush=True)
            source = SOURCES[model]
            fetch_archive(model, source, folder, files)
        ok = ready(folder, files)
        print(f"{model}: {'ok' if ok else 'DIFFERS'}", flush=True)
        if not ok:
            failed.append(model)
    notices = ROOT / "csharp/native/opus/MODEL-NOTICES.md"
    if not args.check:
        shutil.copyfile(notices, output / "MODEL-NOTICES.md")
    elif not (output / "MODEL-NOTICES.md").is_file() or (output / "MODEL-NOTICES.md").read_bytes() != notices.read_bytes():
        failed.append("MODEL-NOTICES.md")
    if failed:
        raise SystemExit(f"Model verification failed: {', '.join(failed)}")


if __name__ == "__main__":
    main()
