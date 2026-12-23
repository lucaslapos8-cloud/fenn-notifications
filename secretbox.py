"""Small secrets in files, encrypted by Windows for the signed-in user (DPAPI):
another account or another PC can't read them."""

import json
import os

import beeperapi


def load(path):
    try:
        with open(path, "rb") as f:
            return json.loads(beeperapi._dpapi(f.read(), False).decode("utf-8"))
    except (OSError, ValueError):
        return None


def save(path, what):
    data = beeperapi._dpapi(json.dumps(what).encode("utf-8"), True)
    with open(path + ".tmp", "wb") as f:
        f.write(data)
    os.replace(path + ".tmp", path)
