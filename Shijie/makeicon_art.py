import sys
from PIL import Image

src, dst = sys.argv[1], sys.argv[2]
im = Image.open(src).convert("RGBA")
W, H = im.size
side = max(W, H)

# 四角取样求平均色，作为留白底色
px = im.load()
samples = []
for (x, y) in [(2,2),(W-3,2),(2,H-3),(W-3,H-3)]:
    samples.append(px[x, y])
r = sum(s[0] for s in samples)//len(samples)
g = sum(s[1] for s in samples)//len(samples)
b = sum(s[2] for s in samples)//len(samples)

# 主画布 1024，等比缩放不裁切，居中留白
master = Image.new("RGBA", (1024, 1024), (r, g, b, 255))
scale = 1024.0 / side
nw, nh = max(1, int(round(W*scale))), max(1, int(round(H*scale)))
im2 = im.resize((nw, nh), Image.LANCZOS)
master.paste(im2, ((1024-nw)//2, (1024-nh)//2), im2)

sizes = [256, 128, 64, 48, 32, 24, 16]
master.save(dst, format="ICO", sizes=[(s, s) for s in sizes])
print("OK %s  src=%dx%d pad=%d,%d  bg=%d,%d,%d  sizes=%s" % (dst, W, H, (1024-nw)//2, (1024-nh)//2, r, g, b, sizes))
