// Packs validated square PNG frames (16..256 px) into a standard multi-resolution Windows .ico buffer.
// Electron's NativeImage::GetHICON(size) on Windows only uses Win32 LoadImage(size) for .ico files loaded from disk,
// so packing per-size PNGs into an .ico lets Windows pick an exact-resolution frame for title bar, taskbar, and Alt+Tab.

const PNG_SIGNATURE = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
const IHDR_TYPE = Buffer.from("IHDR", "ascii");
const MIN_PNG_BYTES = 33; // 8 sig + 4 len + 4 "IHDR" + 13 IHDR data + 4 CRC
const MIN_DIM = 16;
const MAX_DIM = 256;
const ICONDIR_SIZE = 6;
const ICONDIRENTRY_SIZE = 16;
const PNG_DATA_URL_PREFIX = "data:image/png;base64,";

/** Returns the square dimension (16..256) of a valid PNG buffer, or null if invalid. */
export function pngSquareSize(buf: Buffer): number | null {
  if (buf.length < MIN_PNG_BYTES) return null;
  if (!buf.subarray(0, 8).equals(PNG_SIGNATURE)) return null;
  if (buf.readUInt32BE(8) !== 13) return null;
  if (!buf.subarray(12, 16).equals(IHDR_TYPE)) return null;
  const width = buf.readUInt32BE(16);
  const height = buf.readUInt32BE(20);
  if (width !== height || width < MIN_DIM || width > MAX_DIM) return null;
  return width;
}

/** Packs square PNG frames into a multi-frame PNG-in-ICO buffer, or returns null if any frame is invalid. */
export function packIco(frames: readonly Buffer[]): Buffer | null {
  if (frames.length === 0 || frames.length > 0xffff) return null;
  const sizes: number[] = [];
  let payloadBytes = 0;
  for (const frame of frames) {
    const dim = pngSquareSize(frame);
    if (dim === null) return null;
    sizes.push(dim);
    payloadBytes += frame.length;
  }

  const headerBytes = ICONDIR_SIZE + ICONDIRENTRY_SIZE * frames.length;
  const out = Buffer.alloc(headerBytes + payloadBytes);
  // ICONDIR: reserved=0, type=1 (ICO), count=frames.length
  out.writeUInt16LE(0, 0);
  out.writeUInt16LE(1, 2);
  out.writeUInt16LE(frames.length, 4);

  let dataOffset = headerBytes;
  for (let i = 0; i < frames.length; i++) {
    const frame = frames[i]!;
    const dim = sizes[i]!;
    const entryOffset = ICONDIR_SIZE + i * ICONDIRENTRY_SIZE;
    const encodedDim = dim === 256 ? 0 : dim;
    out.writeUInt8(encodedDim, entryOffset); // width (0 means 256)
    out.writeUInt8(encodedDim, entryOffset + 1); // height (0 means 256)
    out.writeUInt8(0, entryOffset + 2); // color palette count
    out.writeUInt8(0, entryOffset + 3); // reserved
    out.writeUInt16LE(1, entryOffset + 4); // color planes
    out.writeUInt16LE(32, entryOffset + 6); // bits per pixel
    out.writeUInt32LE(frame.length, entryOffset + 8); // bytes in resource
    out.writeUInt32LE(dataOffset, entryOffset + 12); // image offset
    frame.copy(out, dataOffset);
    dataOffset += frame.length;
  }

  return out;
}

/** Decodes a list of PNG data URLs and packs them into an .ico buffer, or returns null on any invalid entry. */
export function packIcoFromDataUrls(dataUrls: readonly string[]): Buffer | null {
  if (dataUrls.length === 0) return null;
  const buffers: Buffer[] = [];
  for (const url of dataUrls) {
    if (!url.startsWith(PNG_DATA_URL_PREFIX)) return null;
    buffers.push(Buffer.from(url.slice(PNG_DATA_URL_PREFIX.length), "base64"));
  }
  return packIco(buffers);
}
