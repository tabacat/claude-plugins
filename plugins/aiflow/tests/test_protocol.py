"""Protocol v1: schemas, examples and the signature vector stay consistent."""
import base64
import copy
import hashlib
import json
import re
import shutil
import subprocess
import tempfile
import unittest
from datetime import datetime
from pathlib import Path

PROTO = Path(__file__).resolve().parent.parent / "protocol"
SCHEMA_URI = "https://json-schema.org/draft/2020-12/schema"
ALLOWED = {
    "type", "properties", "required", "additionalProperties", "const", "enum", "pattern",
    "minLength", "maxLength", "format", "items", "minItems", "contains", "title",
    "description", "$schema", "$id",
}
TYPES = {
    "object": dict, "array": list, "string": str, "integer": int, "boolean": bool,
    "number": (int, float), "null": type(None),
}


def load(path):
    return json.loads(path.read_text(encoding="utf-8"))


def schemas():
    return sorted(p for p in PROTO.glob("*.json"))


def check_keywords(schema, where):
    bad = []
    for key, value in schema.items():
        if key not in ALLOWED:
            bad.append(f"{where}: {key}")
        if key == "properties":
            for name, sub in value.items():
                bad += check_keywords(sub, f"{where}.{name}")
        elif key in ("items", "contains"):
            bad += check_keywords(value, f"{where}.{key}")
    return bad


def validate(value, schema, path="$"):
    """A validator of the keyword subset. Returns a list of errors."""
    errors = []
    if "const" in schema and value != schema["const"]:
        errors.append(f"{path}: not const")
    if "enum" in schema and value not in schema["enum"]:
        errors.append(f"{path}: not in enum")
    if "type" in schema:
        want = TYPES[schema["type"]]
        ok = isinstance(value, want)
        if schema["type"] in ("integer", "number") and isinstance(value, bool):
            ok = False
        if not ok:
            return errors + [f"{path}: not {schema['type']}"]
    if isinstance(value, str):
        if len(value) < schema.get("minLength", 0):
            errors.append(f"{path}: too short")
        if len(value) > schema.get("maxLength", 10**9):
            errors.append(f"{path}: too long")
        if "pattern" in schema and not re.search(schema["pattern"], value):
            errors.append(f"{path}: pattern")
        if schema.get("format") == "date-time":
            try:
                datetime.fromisoformat(value.replace("Z", "+00:00"))
            except ValueError:
                errors.append(f"{path}: date-time")
    if isinstance(value, dict):
        props = schema.get("properties", {})
        for name in schema.get("required", []):
            if name not in value:
                errors.append(f"{path}.{name}: missing")
        for name, item in value.items():
            if name in props:
                errors += validate(item, props[name], f"{path}.{name}")
            elif schema.get("additionalProperties") is False:
                errors.append(f"{path}.{name}: unknown field")
    if isinstance(value, list):
        if len(value) < schema.get("minItems", 0):
            errors.append(f"{path}: too few items")
        for i, item in enumerate(value):
            if "items" in schema:
                errors += validate(item, schema["items"], f"{path}[{i}]")
        if "contains" in schema and not any(
                not validate(item, schema["contains"]) for item in value):
            errors.append(f"{path}: contains")
    return errors


def b64u(data):
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode()


def b64u_decode(text):
    return base64.urlsafe_b64decode(text + "=" * (-len(text) % 4))


class SchemaTests(unittest.TestCase):
    def test_expected_schemas_exist(self):
        names = {p.name for p in schemas()}
        self.assertEqual(names, {
            "challenge.request.json", "challenge.response.json", "enroll.request.json",
            "enroll.response.json", "token.request.json", "token.response.json",
            "node-status.403.json", "node-status.409.json", "error.json",
            "unsupported-protocol.426.json", "state.request.json", "commands.response.json",
            "command-result.request.json",
        })

    def test_schema_headers_and_keywords(self):
        for path in schemas():
            with self.subTest(path.name):
                schema = load(path)
                self.assertEqual(schema["$schema"], SCHEMA_URI)
                self.assertTrue(schema.get("title"))
                self.assertTrue(schema.get("description"))
                self.assertEqual(check_keywords(schema, path.name), [])
                self.assertIs(schema["additionalProperties"], False)

    def test_every_schema_has_valid_examples(self):
        for path in schemas():
            with self.subTest(path.name):
                stem = path.name[:-len(".json")]
                examples = sorted((PROTO / "examples").glob(f"{stem}.example*.json"))
                self.assertTrue(examples, "no example")
                schema = load(path)
                for example in examples:
                    self.assertEqual(validate(load(example), schema), [], example.name)

    def test_every_example_belongs_to_a_schema(self):
        stems = {p.name[:-len(".json")] for p in schemas()}
        for example in (PROTO / "examples").glob("*.json"):
            self.assertTrue(
                any(example.name.startswith(s + ".example") for s in stems), example.name)

    def test_negative_cases(self):
        enroll = load(PROTO / "enroll.request.json")
        good = load(PROTO / "examples" / "enroll.request.example.json")
        extra = dict(good, surprise=1)
        self.assertTrue(validate(extra, enroll))
        self.assertTrue(validate(dict(good, name="x" * 65), enroll))
        self.assertTrue(validate(dict(good, name=""), enroll))
        self.assertTrue(validate(dict(good, challenge="short"), enroll))
        error = load(PROTO / "error.json")
        self.assertTrue(validate({"error": "made_up", "message": "x"}, error))
        challenge = load(PROTO / "challenge.response.json")
        ok = load(PROTO / "examples" / "challenge.response.example.json")
        self.assertTrue(validate(dict(ok, expires_at="2026-12-07T10:00:00+03:00"), challenge))
        unsupported = load(PROTO / "unsupported-protocol.426.json")
        self.assertTrue(validate({"error": "unsupported_protocol", "supported": [2]}, unsupported))
        self.assertTrue(validate({"error": "unsupported_protocol", "supported": []}, unsupported))
        self.assertTrue(validate(copy.deepcopy({"status": "approved"}),
                                 load(PROTO / "node-status.403.json")))


class SignatureVectorTests(unittest.TestCase):
    def setUp(self):
        self.dir = PROTO / "examples" / "signature"
        self.vector = load(self.dir / "vector.json")

    def pem_der(self):
        body = "".join(
            line for line in self.vector["public_key"].splitlines() if not line.startswith("-----"))
        return base64.b64decode(body)

    def test_pem_file_matches_vector(self):
        pem = (self.dir / "public.pem").read_text(encoding="utf-8")
        self.assertEqual(pem.replace("\r\n", "\n"), self.vector["public_key"])

    def test_node_id_is_base64url_of_spki_sha256(self):
        node_id = self.vector["node_id"]
        self.assertEqual(node_id, b64u(hashlib.sha256(self.pem_der()).digest()))
        self.assertEqual(len(node_id), 43)

    def test_message_is_the_signing_string(self):
        v = self.vector
        want = "\n".join(["aiflow-node-v1", v["purpose"], v["origin"], v["node_id"], v["challenge"]])
        self.assertEqual(v["message"], want)
        self.assertFalse(v["message"].endswith("\n"))
        self.assertIn(v["purpose"], ("enroll", "token"))
        self.assertFalse(v["origin"].endswith("/"))

    def test_fields_match_schemas(self):
        v = self.vector
        token = load(PROTO / "token.request.json")
        body = {"node_id": v["node_id"], "challenge": v["challenge"], "signature": v["signature"]}
        self.assertEqual(validate(body, token), [])

    @unittest.skipUnless(shutil.which("openssl"), "openssl is not on PATH")
    def test_openssl_verifies_signature(self):
        with tempfile.TemporaryDirectory() as tmp:
            tmp = Path(tmp)
            (tmp / "sig.der").write_bytes(b64u_decode(self.vector["signature"]))
            (tmp / "message.txt").write_bytes(self.vector["message"].encode("utf-8"))
            (tmp / "public.pem").write_bytes(self.vector["public_key"].encode("ascii"))
            cmd = ["openssl", "dgst", "-sha256", "-verify", "public.pem",
                   "-signature", "sig.der", "message.txt"]
            ok = subprocess.run(cmd, cwd=tmp, capture_output=True, text=True)
            self.assertEqual(ok.returncode, 0, ok.stdout + ok.stderr)
            (tmp / "message.txt").write_bytes(self.vector["message"].encode("utf-8") + b"x")
            bad = subprocess.run(cmd, cwd=tmp, capture_output=True, text=True)
            self.assertNotEqual(bad.returncode, 0)


if __name__ == "__main__":
    unittest.main()
