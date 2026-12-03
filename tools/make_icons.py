"""Renders the Peek icon (the pill with an eye) from the same geometry as src/Peek/Assets/Brand/mark.svg.
PIL + numpy only, so it runs anywhere (the PowerShell tools need Windows).

    python tools/make_icons.py src/Peek/Assets/Brand [website] [--sheet icon-sheet.png]

Writes logo-512.png and Peek.ico (16-256 px) into the first folder; with the second (the website folder,
which holds assets/) also assets/favicon.ico and assets/apple-touch-icon.png.
tools/check_icon.py verifies the result."""
import math, struct, sys, os
from PIL import Image, ImageDraw, ImageFont
import numpy as np

PINK = (0xFD, 0x03, 0x88)
ORANGE = (0xFC, 0x6F, 0x18)
TILE = (0x0B, 0x0E, 0x17)

# mark.svg geometry (1024-unit box)
PILL = (132, 322, 892, 702)          # x0, y0, x1, y1 (radius = height / 2)
EYE = [  # cubic beziers: (p0, c1, c2, p3)
    ((312, 512), (384, 648), (640, 648), (712, 512)),
    ((712, 512), (640, 376), (384, 376), (312, 512)),
]
PUPIL = (512, 512, 60)               # cx, cy, r

def bezier(p0, c1, c2, p3, n=96):
    pts = []
    for i in range(n + 1):
        t = i / n
        mt = 1 - t
        x = mt**3 * p0[0] + 3 * mt**2 * t * c1[0] + 3 * mt * t**2 * c2[0] + t**3 * p3[0]
        y = mt**3 * p0[1] + 3 * mt**2 * t * c1[1] + 3 * mt * t**2 * c2[1] + t**3 * p3[1]
        pts.append((x, y))
    return pts

def eye_polygon(open_=1.0, look=(0.0, 0.0)):
    pts = []
    for seg in EYE:
        pts += bezier(*seg)[:-1]
    cx, cy = 512, 512
    return [(x, cy + (y - cy) * open_) for x, y in pts]  # squash around the eye's centre line

def render_mark(size, mark_scale, ss=None, tile=True, look=(0.0, 0.0), open_=1.0, radius=0.23):
    """RGBA image `size` px. The pill's width is mark_scale * size."""
    if ss is None:  # supersampling factor; kept low for big sizes so the float buffers stay small
        ss = 8 if size <= 64 else (4 if size <= 256 else 3)
    S = size * ss
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    if tile:
        d = ImageDraw.Draw(img)
        d.rounded_rectangle((0, 0, S - 1, S - 1), radius=radius * S, fill=TILE + (255,))
    k = mark_scale * S / (PILL[2] - PILL[0])
    ox = S / 2 - 512 * k
    oy = S / 2 - 512 * k
    def T(pts):
        return [(ox + x * k, oy + y * k) for x, y in pts]
    # pill mask
    pill = Image.new("L", (S, S), 0)
    ImageDraw.Draw(pill).rounded_rectangle(T([(PILL[0], PILL[1]), (PILL[2], PILL[3])]), radius=(PILL[3] - PILL[1]) / 2 * k, fill=255)
    # eye mask
    eye = Image.new("L", (S, S), 0)
    ImageDraw.Draw(eye).polygon(T(eye_polygon(open_)), fill=255)
    # pupil mask
    pupil = Image.new("L", (S, S), 0)
    cx, cy, r = PUPIL
    ex = (PILL[2] - PILL[0])  # 760
    px = cx + look[0] * 400 * 0.16
    py = cy + look[1] * 204 * 0.12
    ImageDraw.Draw(pupil).ellipse(T([(px - r, py - r), (px + r, py + r)]), fill=255)
    # combine: pill minus eye, plus pupil (clipped to the eye)
    P = np.asarray(pill, dtype=np.float32) / 255
    E = np.asarray(eye, dtype=np.float32) / 255
    U = np.asarray(pupil, dtype=np.float32) / 255
    M = P * (1 - E) + U * E
    # horizontal gradient across the pill
    xs = np.arange(S, dtype=np.float32)
    t = np.clip((xs - (ox + PILL[0] * k)) / ((PILL[2] - PILL[0]) * k), 0, 1)
    grad = np.zeros((S, S, 4), dtype=np.float32)
    for c in range(3):
        grad[:, :, c] = PINK[c] + (ORANGE[c] - PINK[c]) * t[None, :]
    grad[:, :, 3] = 255
    base = np.asarray(img, dtype=np.float32)
    a = M[:, :, None]
    out = base * (1 - a) + grad * a
    out[:, :, 3] = np.maximum(base[:, :, 3], M * 255)
    img = Image.fromarray(np.clip(out + 0.5, 0, 255).astype(np.uint8), "RGBA")
    return img.resize((size, size), Image.LANCZOS)

def ico_image(img):
    """One icon image in the classic BMP layout: BITMAPINFOHEADER, BGRA pixels bottom-up, then the 1-bpp AND mask."""
    s = img.size[0]
    a = np.asarray(img.convert("RGBA"), dtype=np.uint8)[::-1]  # bottom-up rows
    bgra = np.ascontiguousarray(a[:, :, [2, 1, 0, 3]]).tobytes()
    row = ((s + 31) // 32) * 4  # mask rows are padded to 4 bytes
    mask = np.zeros((s, row), dtype=np.uint8)
    clear = a[:, :, 3] == 0
    for x in range(s):
        mask[clear[:, x], x // 8] |= 0x80 >> (x % 8)
    header = struct.pack("<IiiHHIIiiII", 40, s, s * 2, 1, 32, 0, len(bgra) + mask.size, 0, 0, 0, 0)
    return header + bgra + mask.tobytes()

def write_ico(path, sizes, mark_scale_for):
    entries = [(s, ico_image(render_mark(s, mark_scale_for(s)))) for s in sizes]
    with open(path, "wb") as f:
        f.write(struct.pack("<HHH", 0, 1, len(entries)))
        offset = 6 + 16 * len(entries)
        for s, data in entries:
            f.write(struct.pack("<BBBBHHII", 0 if s == 256 else s, 0 if s == 256 else s, 0, 0, 1, 32, len(data), offset))
            offset += len(data)
        for s, data in entries:
            f.write(data)

def scale_for(size):
    return 0.86 if size <= 32 else (0.8 if size <= 64 else 0.74)

if __name__ == "__main__":
    args = [a for i, a in enumerate(sys.argv[1:], 1) if a != "--sheet" and sys.argv[i - 1] != "--sheet"]
    if not args:
        sys.exit(__doc__)
    brand = args[0]
    web = args[1] if len(args) > 1 else None
    os.makedirs(brand, exist_ok=True)
    render_mark(512, 0.74).save(os.path.join(brand, "logo-512.png"))
    write_ico(os.path.join(brand, "Peek.ico"), [16, 24, 32, 48, 64, 128, 256], scale_for)
    print("wrote", brand)
    # contact sheet for review
    sheet = Image.new("RGBA", (1100, 420), (40, 40, 48, 255))
    x = 20
    for s in [256, 128, 64, 48, 32, 24, 16]:
        im = render_mark(s, scale_for(s))
        sheet.alpha_composite(im, (x, 20))
        x += s + 24
    # poses
    x = 20
    for look, op in [((0, 0), 1.0), ((-1, 0), 1.0), ((1, 0), 1.0), ((0, -1), 1.0), ((0.6, 0.6), 0.5), ((0, 0), 0.12)]:
        im = render_mark(128, 0.9, tile=False, look=look, open_=op)
        sheet.alpha_composite(im, (x, 290))
        x += 150
    if "--sheet" in sys.argv:
        sheet.save(sys.argv[sys.argv.index("--sheet") + 1])
    if web:
        os.makedirs(os.path.join(web, "assets"), exist_ok=True)
        render_mark(180, 0.74).save(os.path.join(web, "assets", "apple-touch-icon.png"))
        write_ico(os.path.join(web, "assets", "favicon.ico"), [16, 24, 32, 48], scale_for)
        print("wrote", web)
