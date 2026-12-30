"""Gera o icone do app (flor de lotus sobre degrade violeta -> ciano) e as imagens do instalador.

    python tools\make_icon.py        (precisa de Pillow; so para quem mexe no desenho)

Saidas: app\Lotus.Player\Assets\app.ico e logo.png, installer\wizard.bmp e wizard-small.bmp.
"""
import math
from pathlib import Path
from PIL import Image, ImageChops, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "app" / "Lotus.Player" / "Assets"
S = 1024                                    # tela de desenho
SS = 2                                      # supersampling
C0, C1 = (108, 72, 247), (28, 196, 232)     # violeta -> ciano (mesmas cores de destaque do app)


def gradient(size):
    """Degrade diagonal sem numpy: faixa horizontal + vertical somadas."""
    w, h = size
    g = Image.linear_gradient("L").resize((w, h))                  # 0..255 de cima para baixo
    gx = g.rotate(90, expand=True).resize((w, h))                  # esquerda -> direita
    t = ImageChops.add(gx, g, scale=2)                             # media dos dois = diagonal
    return Image.merge("RGB", [t.point(lambda v, a=a, b=b: int(a + (b - a) * v / 255)) for a, b in zip(C0, C1)])


def petal(angle, length, width, base):
    """Petala pontuda (duas curvas de bezier), girada 'angle' graus em torno da base."""
    def side(sign, n=48):
        pts = []
        for i in range(n + 1):
            t = i / n
            p = [(0, 0), (sign * width, -0.20 * length), (sign * width * 0.45, -0.72 * length), (0, -length)]
            x = sum(c * q[0] for c, q in zip(((1 - t) ** 3, 3 * t * (1 - t) ** 2, 3 * t * t * (1 - t), t ** 3), p))
            y = sum(c * q[1] for c, q in zip(((1 - t) ** 3, 3 * t * (1 - t) ** 2, 3 * t * t * (1 - t), t ** 3), p))
            pts.append((x, y))
        return pts
    outline = side(1) + side(-1)[::-1]
    a = math.radians(angle)
    ca, sa = math.cos(a), math.sin(a)
    return [(base[0] + x * ca - y * sa, base[1] + x * sa + y * ca) for x, y in outline]


def flower(size, with_tile=True):
    """RGBA 'size': a flor (branca) sobre o ladrilho arredondado em degrade, ou so a flor se with_tile=False."""
    n = S * SS
    k = SS
    grad = gradient((n, n))
    out = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    if with_tile:
        m = Image.new("L", (n, n), 0)
        ImageDraw.Draw(m).rounded_rectangle((24 * k, 24 * k, n - 24 * k, n - 24 * k), radius=226 * k, fill=255)
        out.paste(grad, mask=m)
    base = (512 * k, 724 * k)
    # de tras para a frente: externas, medias, central; cada uma abre uma fresta na anterior
    layers = [(-66, 330, 118, 150), (66, 330, 118, 150), (-33, 392, 132, 215), (33, 392, 132, 215), (0, 428, 146, 255)]
    for ang, length, width, alpha in layers:
        poly = petal(ang, length * 1.10 * k, width * 1.10 * k, base)
        mask = Image.new("L", (n, n), 0)
        ImageDraw.Draw(mask).polygon(poly, fill=255)
        gap = mask.filter(ImageFilter.GaussianBlur(9 * k)).point(lambda v: 255 if v > 12 else 0)  # fresta de ~9 px
        if with_tile:
            out.paste(grad, mask=gap)                               # apaga o que estava atras
        else:
            out.paste((0, 0, 0, 0), mask=gap)
        white = Image.new("RGBA", (n, n), (255, 255, 255, alpha))
        out.alpha_composite(Image.composite(white, Image.new("RGBA", (n, n), (0, 0, 0, 0)), mask))
    return out.resize((size, size), Image.LANCZOS)


def main():
    ASSETS.mkdir(parents=True, exist_ok=True)
    big = flower(1024)
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    big.save(ASSETS / "app.ico", sizes=[(s, s) for s in sizes])
    flower(256).save(ASSETS / "logo.png")
    # instalador (Inno Setup): lateral 164x314 e canto 55x55
    side = gradient((164 * 4, 314 * 4))
    f = flower(150 * 4, with_tile=False)
    side = side.convert("RGBA")
    side.alpha_composite(f, (7 * 4, 70 * 4))
    side.convert("RGB").resize((164, 314), Image.LANCZOS).save(ROOT / "installer" / "wizard.bmp")
    small = Image.new("RGBA", (55, 55), (255, 255, 255, 255))
    small.alpha_composite(flower(55))
    small.convert("RGB").save(ROOT / "installer" / "wizard-small.bmp")
    big.resize((512, 512), Image.LANCZOS).save(ROOT / "docs" / "icone.png")
    print("ok")


if __name__ == "__main__":
    main()
