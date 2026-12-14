# The Face meter's figure, as dots: from Blender Studio's Human Base Meshes bundle (CC0,
# download.blender.org/demo/asset-bundles/human-base-meshes/), its realistic female body with its
# sculpted detail. Writes face.bin.gz: the skin's dots with their normals, which part each is, how
# much each follows the head and each expression; a long dress's dots; the hair's roots; the eyes.
#
#   blender -b --factory-startup human_base_meshes_bundle.blend --python 3d-objects/export-face.py -- <face.bin.gz>
#
# Units are metres, x to her left... seen from the front: x to the viewer's right, y away from the
# viewer (she faces -y), z up; the origin under her feet, on her middle.
import gzip
import math
import random
import struct
import sys

import bpy
import numpy as np
from mathutils import Vector

out = sys.argv[sys.argv.index("--") + 1]
random.seed(11)
rng = np.random.default_rng(11)

body = bpy.data.objects["GEO-body_female_realistic"]
cx = body.matrix_world.translation.x
eyes = [bpy.data.objects["GEO-body_female_realistic.eye.R"], bpy.data.objects["GEO-body_female_realistic.eye.L"]]

# Every object but these out of the way, so the evaluation is only hers.
multires = body.modifiers[0]


def evaluated(level):
    multires.levels = level
    dg = bpy.context.evaluated_depsgraph_get()
    ob = body.evaluated_get(dg)
    me = ob.to_mesh()
    n = len(me.vertices)
    co = np.empty(n * 3, dtype=np.float32); me.vertices.foreach_get("co", co); co = co.reshape(n, 3)
    no = np.empty(n * 3, dtype=np.float32); me.vertices.foreach_get("normal", no); no = no.reshape(n, 3)
    # Each vertex's face set: from the polygons it is a corner of.
    fs_attr = me.attributes.get(".sculpt_face_set")
    sets = np.zeros(n, dtype=np.int32)
    if fs_attr is not None:
        fs = np.empty(len(me.polygons), dtype=np.int32); fs_attr.data.foreach_get("value", fs)
        loops = np.empty(len(me.loops), dtype=np.int32); me.loops.foreach_get("vertex_index", loops)
        starts = np.empty(len(me.polygons), dtype=np.int32); me.polygons.foreach_get("loop_start", starts)
        counts = np.empty(len(me.polygons), dtype=np.int32); me.polygons.foreach_get("loop_total", counts)
        poly_of_loop = np.repeat(np.arange(len(me.polygons)), counts)
        sets[loops] = fs[poly_of_loop]
    ob.to_mesh_clear()
    # Local coordinates: already centred on her middle (the object sits at x = cx).
    return co, no, sets


HEAD_SETS = {17, 2, 3, 4, 5, 7, 8, 22}
FACE_SETS = {2, 3, 7, 8, 22}
ARM_SETS = {20, 21, 11, 12}
HAND_SETS = {9, 10} | set(range(64, 104))
FOOT_SETS = {13, 14} | set(range(25, 64))
TORSO_SETS = {1, 19, 18}
LEG_SETS = {23, 24, 15, 16}

# --- landmarks -------------------------------------------------------------------------------
co2, no2, sets2 = evaluated(2)


def on_face(x, z):
    """The point of the face's front at (x, z): the most forward one near there."""
    near = (np.abs(co2[:, 0] - x) < 0.0025) & (np.abs(co2[:, 2] - z) < 0.0025) & (co2[:, 1] < -0.05)
    pts = co2[near]
    return Vector(pts[np.argmin(pts[:, 1])])


EYE_Z = 1.5344
MOUTH_Z = 1.467
marks = {
    "mouthR": on_face(-0.0249, MOUTH_Z), "mouthL": on_face(0.0249, MOUTH_Z),
    "cheekR": on_face(-0.039, 1.500), "cheekL": on_face(0.039, 1.500),
    "browR": on_face(-0.034, 1.551), "browL": on_face(0.034, 1.551),
    "lidR": on_face(-0.033, 1.5435), "lidL": on_face(0.033, 1.5435),
    "lipTop": on_face(0.0, 1.474), "lipLow": on_face(0.0, 1.458),
}
NECK = Vector((0.0, -0.025, 1.40))     # the head turns about here
JAW = Vector((0.0, -0.035, 1.505))     # the jaw opens about here
for k, v in marks.items():
    print("mark", k, tuple(round(c, 4) for c in v))


def falloff(points, centre, radius):
    d = np.linalg.norm(points - np.array(centre, dtype=np.float32), axis=1)
    return np.exp(-(d / radius) ** 2)


def weights(points, sets):
    """How much each point follows the head and each expression, 0-1."""
    z = points[:, 2]; y = points[:, 1]; x = points[:, 0]
    head = np.clip((z - 1.37) / 0.07, 0, 1)
    head[np.isin(sets, list(HEAD_SETS))] = np.maximum(head[np.isin(sets, list(HEAD_SETS))], np.clip((z[np.isin(sets, list(HEAD_SETS))] - 1.36) / 0.05, 0, 1))
    front = np.clip((-0.04 - y) / 0.03, 0, 1)
    smile = np.maximum(falloff(points, marks["mouthR"], 0.017), falloff(points, marks["mouthL"], 0.017)) * front
    cheek = np.maximum(falloff(points, marks["cheekR"], 0.02), falloff(points, marks["cheekL"], 0.02)) * front
    # The jaw: below the lips, down over the chin, fading into the neck and towards the ears.
    jaw = np.clip((MOUTH_Z - 0.0015 - z) / 0.006, 0, 1) * np.clip((z - 1.395) / 0.03, 0, 1) * np.clip((-0.015 - y) / 0.03, 0, 1)
    jaw *= np.clip(1 - (np.abs(x) - 0.03) / 0.03, 0, 1)
    browR = falloff(points, marks["browR"], 0.02) * front
    browL = falloff(points, marks["browL"], 0.02) * front
    lid = np.maximum(falloff(points, marks["lidR"], 0.009), falloff(points, marks["lidL"], 0.009)) * front
    return np.stack([head, smile, cheek, jaw, browR, browL, lid], axis=1)


# --- the skin's dots ------------------------------------------------------------------------
def pick(co, no, sets, keep):
    chosen = rng.random(len(co)) < keep
    return co[chosen], no[chosen], sets[chosen]


skin_parts = []
# The face, densest: level 2's vertices follow the sculpt's own lines.
face_like = np.isin(sets2, list(FACE_SETS)) | (np.isin(sets2, [17]) & (co2[:, 1] < -0.075) & (co2[:, 2] < 1.60) & (co2[:, 2] > 1.40))
c, n, s = pick(co2[face_like], no2[face_like], sets2[face_like], 0.42)
skin_parts.append((c, n, s, 0))
# The rest of the head and the neck: sparser - the hair covers most of it.
rest_head = np.isin(sets2, [17, 4, 5]) & ~face_like
c, n, s = pick(co2[rest_head], no2[rest_head], sets2[rest_head], 0.10)
skin_parts.append((c, n, s, 0))

co1, no1, sets1 = evaluated(1)
# Shoulders and the top of the chest above the dress, the arms, the hands; the feet below the hem.
shoulders = np.isin(sets1, [1]) & (co1[:, 2] > 1.27)
arms = np.isin(sets1, list(ARM_SETS))
hands = np.isin(sets1, list(HAND_SETS))
feet = np.isin(sets1, list(FOOT_SETS)) | (np.isin(sets1, [15, 16]) & (co1[:, 2] < 0.11))
for mask, keep in ((shoulders, 0.5), (arms, 0.45), (hands, 0.5), (feet, 0.35)):
    c, n, s = pick(co1[mask], no1[mask], sets1[mask], keep)
    skin_parts.append((c, n, s, 1))

# The dress: a bodice just over the body from under the arms to the hips, then a long skirt
# flaring to the ankles - made as rings, so it can swing.
bodice = np.isin(sets1, [1, 19, 18]) & (co1[:, 2] <= 1.27) & (co1[:, 2] > 0.90)
c, n, s = pick(co1[bodice], no1[bodice], sets1[bodice], 0.6)
c = c + n * 0.008
skin_parts.append((c, n, s, 2))

skirt = []
TOP, HEM = 0.93, 0.10
rings, around = 46, 130
for r in range(rings):
    v = r / (rings - 1)
    z = TOP + (HEM - TOP) * v
    flare = v ** 1.4
    rx = 0.165 + 0.19 * flare
    ry = 0.115 + 0.17 * flare
    for a in range(around):
        t = 2 * math.pi * (a + 0.5 * (r % 2)) / around + random.uniform(-0.01, 0.01)
        px = rx * math.sin(t); py = -0.01 + ry * -math.cos(t)
        nrm = Vector((math.sin(t) / rx, -math.cos(t) / ry, 0.15)).normalized()
        skirt.append((px, py, z, nrm.x, nrm.y, nrm.z, v))
skirt = np.array(skirt, dtype=np.float32)

# --- hair roots: over the scalp behind a hairline ------------------------------------------
scalp = np.isin(sets2, [17]) & (
    ((co2[:, 1] < -0.085) & (co2[:, 2] > 1.603)) |                                    # the forehead's line
    ((co2[:, 1] >= -0.085) & (co2[:, 1] < -0.02) & (co2[:, 2] > 1.555 + 0.25 * np.maximum(0, np.abs(co2[:, 0]) - 0.06))) |
    ((co2[:, 1] >= -0.02) & (co2[:, 2] > 1.445)))
scalp &= ~((np.abs(co2[:, 0]) > 0.062) & (co2[:, 2] < 1.555) & (co2[:, 1] < 0.02))     # round the ears
idx = np.flatnonzero(scalp)
roots = rng.choice(idx, size=min(1700, len(idx)), replace=False)
hair = []
for i in roots:
    p = co2[i]; nrm = no2[i]
    # Longer at the back, shorter round the face.
    back = np.clip((p[1] + 0.06) / 0.12, 0, 1)
    length = 0.36 + 0.16 * back + random.uniform(-0.04, 0.05)
    hair.append((p[0], p[1], p[2], nrm[0], nrm[1], nrm[2], length))
hair = np.array(hair, dtype=np.float32)

# --- write ----------------------------------------------------------------------------------
points = np.concatenate([p[0] for p in skin_parts])
normals = np.concatenate([p[1] for p in skin_parts])
psets = np.concatenate([p[2] for p in skin_parts])
kinds = np.concatenate([np.full(len(p[0]), p[3], dtype=np.uint8) for p in skin_parts])
w = weights(points, psets)
skirt_w = np.zeros((len(skirt), 7), dtype=np.float32); skirt_w[:, 0] = 0.0
print("skin", len(points), "skirt", len(skirt), "hair roots", len(hair))

with gzip.open(out, "wb") as f:
    f.write(b"MPF1")
    def vec(v): f.write(struct.pack("<3f", *v))
    vec(NECK); vec(JAW)
    for e in eyes:
        centre = e.matrix_world.translation
        vec((centre.x - cx, centre.y, centre.z))
        f.write(struct.pack("<f", max(e.dimensions) / 2))
    for k in ("mouthR", "mouthL", "browR", "browL", "lidR", "lidL"):
        vec(marks[k])
    # Skin and bodice: position, normal (half floats), kind, part's set, the 7 weights (bytes).
    f.write(struct.pack("<i", len(points) + len(skirt)))
    for i in range(len(points)):
        f.write(np.array([*points[i], *normals[i]], dtype=np.float16).tobytes())
        f.write(struct.pack("<BB", kinds[i], min(255, int(psets[i]))))
        f.write(bytes(int(round(x * 255)) for x in np.clip(w[i], 0, 1)))
    # The skirt: kind 3, the first weight is how far down it is (0 at the waist, 1 at the hem).
    for row in skirt:
        f.write(np.array(row[:6], dtype=np.float16).tobytes())
        f.write(struct.pack("<BB", 3, 0))
        f.write(bytes([int(round(row[6] * 255)), 0, 0, 0, 0, 0, 0]))
    f.write(struct.pack("<i", len(hair)))
    for row in hair:
        f.write(np.array(row, dtype=np.float16).tobytes())
print("wrote", out)
