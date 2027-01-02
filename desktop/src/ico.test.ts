import { test } from "node:test";
import assert from "node:assert/strict";
import { packIco, packIcoFromDataUrls, pngSquareSize } from "./ico";

function fakePng(width: number, height: number, payload: Buffer = Buffer.from([1, 2, 3, 4])): Buffer {
  const buf = Buffer.alloc(33 + payload.length);
  Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]).copy(buf, 0);
  buf.writeUInt32BE(13, 8); // IHDR length
  buf.write("IHDR", 12, "ascii");
  buf.writeUInt32BE(width, 16);
  buf.writeUInt32BE(height, 20);
  payload.copy(buf, 33);
  return buf;
}

test("packs multiple PNG frames into a valid ICO binary with 256 encoded as 0", () => {
  const f16 = fakePng(16, 16, Buffer.from([0xaa]));
  const f32 = fakePng(32, 32, Buffer.from([0xbb, 0xcc]));
  const f256 = fakePng(256, 256, Buffer.from([0xdd, 0xee, 0xff]));

  const ico = packIco([f16, f32, f256]);
  assert.ok(ico);

  // ICONDIR header
  assert.equal(ico.readUInt16LE(0), 0);
  assert.equal(ico.readUInt16LE(2), 1);
  assert.equal(ico.readUInt16LE(4), 3);

  const expectedHeader = 6 + 3 * 16;
  assert.equal(ico.length, expectedHeader + f16.length + f32.length + f256.length);

  const expected = [
    { dim: 16, buf: f16, offset: expectedHeader },
    { dim: 32, buf: f32, offset: expectedHeader + f16.length },
    { dim: 0, buf: f256, offset: expectedHeader + f16.length + f32.length },
  ];

  for (let i = 0; i < expected.length; i++) {
    const entry = 6 + i * 16;
    const exp = expected[i]!;
    assert.equal(ico.readUInt8(entry), exp.dim);
    assert.equal(ico.readUInt8(entry + 1), exp.dim);
    assert.equal(ico.readUInt8(entry + 2), 0);
    assert.equal(ico.readUInt8(entry + 3), 0);
    assert.equal(ico.readUInt16LE(entry + 4), 1);
    assert.equal(ico.readUInt16LE(entry + 6), 32);
    assert.equal(ico.readUInt32LE(entry + 8), exp.buf.length);
    assert.equal(ico.readUInt32LE(entry + 12), exp.offset);
    assert.deepEqual(ico.subarray(exp.offset, exp.offset + exp.buf.length), exp.buf);
  }
});

test("rejects empty lists, non-PNG data, non-square, and out-of-range dimensions", () => {
  assert.equal(packIco([]), null);
  assert.equal(pngSquareSize(Buffer.from("not a png")), null);
  assert.equal(packIco([Buffer.from("not a png")]), null);
  assert.equal(packIco([fakePng(15, 15)]), null);
  assert.equal(packIco([fakePng(257, 257)]), null);
  assert.equal(packIco([fakePng(24, 32)]), null);
  assert.equal(packIco([fakePng(24, 24), fakePng(512, 512)]), null);

  const badChunk = fakePng(24, 24);
  badChunk.write("tEXt", 12, "ascii");
  assert.equal(pngSquareSize(badChunk), null);
});

test("packIcoFromDataUrls decodes PNG data URLs and rejects invalid prefixes", () => {
  const f24 = fakePng(24, 24);
  const f48 = fakePng(48, 48);
  const ico = packIcoFromDataUrls([
    `data:image/png;base64,${f24.toString("base64")}`,
    `data:image/png;base64,${f48.toString("base64")}`,
  ]);
  assert.ok(ico);
  assert.equal(ico.readUInt16LE(4), 2);
  assert.equal(packIcoFromDataUrls([]), null);
  assert.equal(packIcoFromDataUrls(["data:image/jpeg;base64,AAAA"]), null);
});
