#!/usr/bin/env python3
"""Fails when a .ico is malformed.

Every image in a Windows icon is either a PNG or a DIB (a BITMAPINFOHEADER / BITMAPCOREHEADER followed by its
pixels). Raw pixels with no header are not an image: Windows shows nothing for them and WPF throws when the file
is loaded, which took Peek down at startup when a generated icon was written that way (v1.0.0).

    python tools/check_icon.py src/Peek/Assets/Brand/Peek.ico website/assets/favicon.ico
"""
import struct
import sys

PNG = b"\x89PNG\r\n\x1a\n"
DIB_HEADERS = {12, 40}  # BITMAPCOREHEADER, BITMAPINFOHEADER (the only ones icons use)
BITS = {1, 4, 8, 16, 24, 32}


def problems(path):
    data = open(path, "rb").read()
    if len(data) < 6:
        return ["the file is too short to be an icon"]
    reserved, kind, count = struct.unpack_from("<HHH", data, 0)
    if reserved != 0 or kind not in (1, 2) or count == 0:
        return [f"bad directory header (reserved {reserved}, type {kind}, {count} images)"]
    if len(data) < 6 + 16 * count:
        return ["the directory is truncated"]
    out = []
    for i in range(count):
        width, height, _, _, _, bpp, size, offset = struct.unpack_from("<BBBBHHII", data, 6 + 16 * i)
        width, height = width or 256, height or 256
        where = f"image {i} ({width}x{height})"
        if size == 0 or offset + size > len(data):
            out.append(f"{where}: {size} bytes at offset {offset} do not fit in the {len(data)}-byte file")
            continue
        if data[offset:offset + 8] == PNG:
            continue
        header = struct.unpack_from("<I", data, offset)[0]
        if header not in DIB_HEADERS:
            out.append(f"{where}: neither a PNG nor a DIB (header size {header}) - Windows and WPF cannot load it")
            continue
        if bpp not in BITS:
            out.append(f"{where}: {bpp} bits per pixel is not an icon depth")
        if header == 40:
            _, dib_width, dib_height, planes, dib_bpp, compression = struct.unpack_from("<IiiHHI", data, offset)
            if dib_width != width or dib_height != 2 * height:
                out.append(f"{where}: the DIB is {dib_width}x{dib_height}, expected {width}x{height * 2} (colour + mask)")
            if planes != 1 or dib_bpp != bpp:
                out.append(f"{where}: the DIB says {planes} plane(s), {dib_bpp} bpp; the directory says {bpp} bpp")
            if compression != 0:
                out.append(f"{where}: compressed DIBs are not valid in icons")
            row = ((width * bpp + 31) // 32) * 4
            need = 40 + row * height + ((width + 31) // 32) * 4 * height
            if size < need:
                out.append(f"{where}: {size} bytes, but {need} are needed for {width}x{height} at {bpp} bpp")
    return out


def main(paths):
    failed = False
    for path in paths:
        try:
            found = problems(path)
        except OSError as ex:
            found = [str(ex)]
        if found:
            failed = True
            for line in found:
                print(f"{path}: {line}")
        else:
            print(f"{path}: ok")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
