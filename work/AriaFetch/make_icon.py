import math
import struct
from pathlib import Path

OUT = Path(__file__).with_name("ryuu.ico")

def inside_polygon(x, y, points):
    hit = False
    j = len(points) - 1
    for i, (xi, yi) in enumerate(points):
        xj, yj = points[j]
        if (yi > y) != (yj > y) and x < (xj - xi) * (y - yi) / (yj - yi + 1e-9) + xi:
            hit = not hit
        j = i
    return hit

def pixel(x, y, n):
    u, v = (x + .5) / n, (y + .5) / n
    # A round violet badge with a small, original anime-inspired mascot.
    if (u - .5) ** 2 + (v - .5) ** 2 > .49 ** 2:
        return (0, 0, 0, 0)
    col = (39, 23, 65, 255) if u < .52 else (75, 35, 88, 255)
    # Small golden dragon horns peek through the hair.
    if inside_polygon(u, v, [(.29,.34),(.24,.12),(.39,.24),(.43,.34)]):
        col = (255, 215, 128, 255)
    if inside_polygon(u, v, [(.57,.33),(.67,.13),(.64,.37)]):
        col = (255, 215, 128, 255)
    # Hair and side locks.
    if inside_polygon(u, v, [(.22,.40),(.24,.23),(.39,.12),(.62,.13),(.77,.27),(.78,.53),(.70,.42),(.63,.37),(.55,.29),(.47,.38),(.34,.43)]):
        col = (105, 40, 112, 255)
    if inside_polygon(u, v, [(.24,.40),(.34,.38),(.35,.66),(.29,.79),(.24,.68)]):
        col = (54, 31, 78, 255)
    if inside_polygon(u, v, [(.66,.38),(.76,.39),(.76,.69),(.70,.80),(.65,.65)]):
        col = (54, 31, 78, 255)
    # Face.
    if ((u - .50) / .225) ** 2 + ((v - .53) / .29) ** 2 < 1:
        col = (255, 226, 234, 255)
    # Bangs.
    if inside_polygon(u, v, [(.27,.39),(.28,.25),(.41,.16),(.62,.16),(.74,.28),(.71,.42),(.62,.39),(.54,.31),(.46,.41),(.37,.42)]):
        col = (116, 43, 120, 255)
    # Eyes and blush.
    for cx in (.415, .585):
        if ((u-cx)/.032)**2 + ((v-.55)/.055)**2 < 1:
            col = (71, 41, 79, 255)
        if ((u-cx)/.018)**2 + ((v-.538)/.018)**2 < 1:
            col = (255, 255, 255, 255)
    for cx in (.35, .65):
        if ((u-cx)/.055)**2 + ((v-.63)/.025)**2 < 1:
            col = (255, 151, 190, 255)
    if ((u-.50)/.035)**2 + ((v-.66)/.018)**2 < 1:
        col = (196, 83, 137, 255)
    # Sakura sparkle.
    if ((u-.76)/.055)**2 + ((v-.20)/.055)**2 < 1:
        col = (255, 151, 202, 255)
    return col

def dib(size):
    rgba = [[pixel(x, y, size) for x in range(size)] for y in range(size)]
    rows = bytearray()
    for y in range(size - 1, -1, -1):
        for r, g, b, a in rgba[y]:
            rows.extend((b, g, r, a))
    mask = bytes(((size + 31) // 32) * 4 * size)
    header = struct.pack("<IIIHHIIIIII", 40, size, size * 2, 1, 32, 0, len(rows), 0, 0, 0, 0)
    return header + rows + mask

images = [(16, dib(16)), (32, dib(32))]
offset = 6 + 16 * len(images)
directory = bytearray()
payload = bytearray()
for size, image in images:
    directory.extend(struct.pack("<BBBBHHII", size, size, 0, 0, 1, 32, len(image), offset))
    payload.extend(image)
    offset += len(image)
OUT.write_bytes(struct.pack("<HHH", 0, 1, len(images)) + directory + payload)
