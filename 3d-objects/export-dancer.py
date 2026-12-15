# The Face meter's dancer: from Blender Studio's Human Base Meshes bundle (CC0,
# download.blender.org/demo/asset-bundles/human-base-meshes/), its realistic female body as a mesh
# with a skeleton of our own: joints found where its parts meet (upper arm and forearm, thigh and
# shin...), each vertex weighted to one or two bones, so the meter can pose her as a dancer.
# Writes dancer.bin.gz: joints, vertices (position, normal, bones, expression weights), triangles,
# hair roots over her scalp, her eyes.
#
#   blender -b --factory-startup human_base_meshes_bundle.blend --python 3d-objects/export-dancer.py -- <dancer.bin.gz>
#
# Units are metres: x to her left (the viewer's right as she faces the viewer), y behind her
# (she faces -y), z up; the origin on the floor under her middle.
import gzip
import struct
import sys

import bpy
import numpy as np
from mathutils.kdtree import KDTree

out = sys.argv[sys.argv.index("--") + 1]
rng = np.random.default_rng(5)

body = bpy.data.objects["GEO-body_female_realistic"]
eyes = [bpy.data.objects["GEO-body_female_realistic.eye.R"], bpy.data.objects["GEO-body_female_realistic.eye.L"]]
cx = body.matrix_world.translation.x
body.modifiers[0].levels = 1
dg = bpy.context.evaluated_depsgraph_get()
ob = body.evaluated_get(dg)
me = ob.to_mesh()
n = len(me.vertices)
co = np.empty(n * 3, np.float32); me.vertices.foreach_get("co", co); co = co.reshape(n, 3)
no = np.empty(n * 3, np.float32); me.vertices.foreach_get("normal", no); no = no.reshape(n, 3)
fs = np.empty(len(me.polygons), np.int32); me.attributes[".sculpt_face_set"].data.foreach_get("value", fs)
loops = np.empty(len(me.loops), np.int32); me.loops.foreach_get("vertex_index", loops)
starts = np.empty(len(me.polygons), np.int32); me.polygons.foreach_get("loop_start", starts)
counts = np.empty(len(me.polygons), np.int32); me.polygons.foreach_get("loop_total", counts)
sets = np.zeros(n, np.int32); sets[loops] = np.repeat(fs, counts)
tris = []
for s, c in zip(starts, counts):
    vs = loops[s:s + c]
    for k in range(1, c - 1):
        tris.append((vs[0], vs[k], vs[k + 1]))
tris = np.array(tris, np.int32)
print("verts", n, "triangles", len(tris))

HEAD = {17, 2, 3, 4, 5, 7, 8, 22}
FACE = {2, 3, 7, 8, 22}
TORSO = {1, 19, 18}


def side(name_sets, sign):
    return np.isin(sets, list(name_sets)) & (np.sign(co[:, 0]) == sign)


def ring(a, b, reach=0.012):
    """Where two parts meet: the middle of part a's vertices near part b."""
    tree = KDTree(int(b.sum()))
    for i, p in enumerate(co[b]):
        tree.insert(p, i)
    tree.balance()
    near = [p for p in co[a] if tree.find(p)[2] < reach]
    return np.mean(near, axis=0)


# --- the skeleton: 0 pelvis, 1 belly, 2 chest, 3 neck, 4 head; per side (L then R) upper arm,
# forearm, hand, thigh, shin, foot, toes. Each bone turns about its joint, its first point.
torso = np.isin(sets, list(TORSO))
joints = {}
for sign, s in ((1, "L"), (-1, "R")):
    upper, fore, hand = side({20, 21}, sign), side({11, 12}, sign), side({9, 10}, sign)
    thigh, shin, foot = side({23, 24}, sign), side({15, 16}, sign), side({13, 14} | set(range(25, 64)), sign)
    # The ring where arm meets trunk runs down into the armpit: the joint itself is higher and out.
    sh = ring(upper, torso)
    joints["shoulder" + s] = np.array([sign * 0.158, sh[1], 1.31], np.float32)
    joints["elbow" + s] = ring(upper, fore)
    joints["wrist" + s] = ring(fore, hand)
    # Likewise the thigh's ring dips to the crotch: the hip joint is out at the side, higher.
    hp = ring(thigh, torso)
    joints["hip" + s] = np.array([sign * 0.085, hp[1], 0.835], np.float32)
    joints["knee" + s] = ring(thigh, shin)
    joints["ankle" + s] = ring(shin, foot)
    f = co[foot]
    tip = f[np.argmin(f[:, 1])]
    joints["toe" + s] = tip
    # The ball of the foot: a little behind the toes' tips, on the sole.
    joints["ball" + s] = np.array([tip[0] - sign * 0.004, tip[1] + 0.055, 0.025], np.float32)
    joints["heel" + s] = np.array([f[:, 0].mean(), f[:, 1].max(), 0.01], np.float32)
    joints["fingers" + s] = co[hand][np.argmin(co[hand][:, 2])]
neck = ring(np.isin(sets, [17]), torso)
joints["neck"] = neck
joints["head"] = neck + np.array([0, -0.01, 0.075], np.float32)
joints["crown"] = joints["head"] + np.array([0, -0.01, 0.15], np.float32)
hips = (joints["hipL"] + joints["hipR"]) / 2
joints["pelvis"] = hips + np.array([0, 0, 0.06], np.float32)
joints["belly"] = np.array([0, -0.01, 1.06], np.float32)
joints["chest"] = np.array([0, -0.01, 1.22], np.float32)
for k, v in joints.items():
    print("joint", k, np.round(v, 3))

# Bones: (name, joint it turns about, joint it reaches, parent bone).
bones = [("pelvis", "pelvis", "belly", -1), ("belly", "belly", "chest", 0), ("chest", "chest", "neck", 1),
         ("neck", "neck", "head", 2), ("head", "head", None, 3)]
for s in ("L", "R"):
    bones += [("upper" + s, "shoulder" + s, "elbow" + s, 2), ("fore" + s, "elbow" + s, "wrist" + s, None),
              ("hand" + s, "wrist" + s, "fingers" + s, None), ("thigh" + s, "hip" + s, "knee" + s, 0),
              ("shin" + s, "knee" + s, "ankle" + s, None), ("foot" + s, "ankle" + s, "ball" + s, None),
              ("toes" + s, "ball" + s, "toe" + s, None)]
names = [b[0] for b in bones]
fixed = []
for i, (name, a, b, parent) in enumerate(bones):
    fixed.append((name, a, b, i - 1 if parent is None else parent))
bones = fixed
index = {b[0]: i for i, b in enumerate(bones)}

# --- weights: each vertex to its part's bone, blended with the next one near their joint.
bone_a = np.zeros(n, np.int32)
bone_b = np.zeros(n, np.int32)
weight = np.zeros(n, np.float32)       # how much of bone_b


def smooth(x):
    x = np.clip(x, 0, 1)
    return x * x * (3 - 2 * x)


def chain(mask, names_, joints_, widths):
    """Vertices in mask along a chain of bones: each joint's blend across its width."""
    p = co[mask]
    k = len(names_)
    a = np.full(len(p), index[names_[0]]); b = a.copy(); w = np.zeros(len(p), np.float32)
    for j in range(1, k):
        jp = joints[joints_[j]]
        nxt = joints[joints_[j + 1]] if j + 1 < len(joints_) else None
        axis = (nxt - jp) if nxt is not None else (jp - joints[joints_[j - 1]])
        axis = axis / np.linalg.norm(axis)
        s = (p - jp) @ axis
        t = smooth(0.5 + s / (2 * widths[j - 1]))
        past = s > -widths[j - 1]
        a = np.where(past, index[names_[j - 1]], a)
        b = np.where(past, index[names_[j]], b)
        w = np.where(past, t, w)
    bone_a[mask] = a; bone_b[mask] = b; weight[mask] = w


z = co[:, 2]
# The trunk by height: pelvis, belly, chest, neck, head.
trunk = np.ones(n, bool)
chain(trunk, ["pelvis", "belly", "chest", "neck", "head"], ["pelvis", "belly", "chest", "neck", "head", "crown"],
      [0.06, 0.07, 0.035, 0.035])
# The head's parts all to the head.
head_parts = np.isin(sets, list(HEAD - {17}))
bone_a[head_parts] = index["head"]; bone_b[head_parts] = index["head"]; weight[head_parts] = 0
for sign, s in ((1, "L"), (-1, "R")):
    # Arm: its parts, and the trunk's vertices round the shoulder.
    arm = side({20, 21, 11, 12, 9, 10} | set(range(64, 104)), sign)
    # Only the trunk out at the shoulder's side follows the arm - not her chest, which lies along
    # the arm's line when it hangs.
    near_shoulder = torso & (np.linalg.norm(co - joints["shoulder" + s], axis=1) < 0.10) & (co[:, 0] * sign > 0.11) & (z > joints["shoulder" + s][2] - 0.035)
    chain(arm | near_shoulder, ["chest", "upper" + s, "fore" + s, "hand" + s],
          ["chest", "shoulder" + s, "elbow" + s, "wrist" + s, "fingers" + s], [0.05, 0.035, 0.02])
    leg = side({23, 24, 15, 16, 13, 14} | set(range(25, 64)), sign)
    near_hip = torso & (np.linalg.norm(co - joints["hip" + s], axis=1) < 0.15) & (np.sign(co[:, 0]) == sign) & (z < joints["hip" + s][2] + 0.03)
    chain(leg | near_hip, ["pelvis", "thigh" + s, "shin" + s, "foot" + s, "toes" + s],
          ["pelvis", "hip" + s, "knee" + s, "ankle" + s, "ball" + s, "toe" + s], [0.08, 0.045, 0.025, 0.015])

# --- her face's expressions, as before: smile, cheek, jaw, brow R, brow L, lid.
def on_face(x, zz):
    near = (np.abs(co[:, 0] - x) < 0.006) & (np.abs(co[:, 2] - zz) < 0.006) & (co[:, 1] < -0.05)
    pts = co[near]
    return pts[np.argmin(pts[:, 1])]


MOUTH_Z = 1.467
marks = {"mouthR": on_face(-0.0249, MOUTH_Z), "mouthL": on_face(0.0249, MOUTH_Z), "cheekR": on_face(-0.039, 1.500),
         "cheekL": on_face(0.039, 1.500), "browR": on_face(-0.034, 1.551), "browL": on_face(0.034, 1.551),
         "lidR": on_face(-0.033, 1.5435), "lidL": on_face(0.033, 1.5435)}
JAW = np.array([0.0, -0.035, 1.505], np.float32)


def falloff(c, r):
    return np.exp(-(np.linalg.norm(co - c, axis=1) / r) ** 2)


front = np.clip((-0.04 - co[:, 1]) / 0.03, 0, 1)
x = co[:, 0]; y = co[:, 1]
expr = np.stack([
    np.maximum(falloff(marks["mouthR"], 0.017), falloff(marks["mouthL"], 0.017)) * front,
    np.maximum(falloff(marks["cheekR"], 0.02), falloff(marks["cheekL"], 0.02)) * front,
    np.clip((MOUTH_Z - 0.0015 - z) / 0.006, 0, 1) * np.clip((z - 1.395) / 0.03, 0, 1) * np.clip((-0.015 - y) / 0.03, 0, 1) * np.clip(1 - (np.abs(x) - 0.03) / 0.03, 0, 1),
    falloff(marks["browR"], 0.02) * front, falloff(marks["browL"], 0.02) * front,
    np.maximum(falloff(marks["lidR"], 0.009), falloff(marks["lidL"], 0.009)) * front], axis=1)
expr[~np.isin(sets, list(HEAD))] = 0

# --- hair roots, spread evenly over the scalp behind a hairline.
cent = np.array([co[t].mean(axis=0) for t in tris])
cs = sets[tris[:, 0]]
scalp = (cs == 17) & (
    ((cent[:, 1] < -0.085) & (cent[:, 2] > 1.603)) |
    ((cent[:, 1] >= -0.085) & (cent[:, 1] < -0.02) & (cent[:, 2] > 1.555 + 0.25 * np.maximum(0, np.abs(cent[:, 0]) - 0.06))) |
    ((cent[:, 1] >= -0.02) & (cent[:, 2] > 1.445)))
scalp &= ~((np.abs(cent[:, 0]) > 0.062) & (cent[:, 2] < 1.555) & (cent[:, 1] < 0.02))
st = tris[scalp]
a, b, c = co[st[:, 0]], co[st[:, 1]], co[st[:, 2]]
area = np.linalg.norm(np.cross(b - a, c - a), axis=1) / 2
ROOTS = 7000
pick = rng.choice(len(st), size=ROOTS, p=area / area.sum())
u = rng.random(ROOTS); v = rng.random(ROOTS)
flip = u + v > 1; u[flip] = 1 - u[flip]; v[flip] = 1 - v[flip]
roots = a[pick] + (b[pick] - a[pick]) * u[:, None] + (c[pick] - a[pick]) * v[:, None]
rn = np.cross(b[pick] - a[pick], c[pick] - a[pick]); rn /= np.linalg.norm(rn, axis=1)[:, None]
rn *= np.sign(((roots - np.array([0, -0.035, 1.55])) * rn).sum(axis=1))[:, None]
back = np.clip((roots[:, 1] + 0.06) / 0.12, 0, 1)
lengths = 0.42 + 0.26 * back + rng.uniform(-0.05, 0.06, ROOTS)

# --- write ----------------------------------------------------------------------------------
with gzip.open(out, "wb") as f:
    f.write(b"MPD1")
    f.write(struct.pack("<i", len(bones)))
    for name, a_, b_, parent in bones:
        start = joints[a_]; end = joints[b_] if b_ else joints[a_] + np.array([0, -0.02, 0.12], np.float32)
        f.write(struct.pack("<i6f", parent, *start, *end))
    for k in ("heelL", "heelR", "toeL", "toeR"):
        f.write(struct.pack("<3f", *joints[k]))
    for e in eyes:
        centre = e.matrix_world.translation
        f.write(struct.pack("<4f", centre.x - cx, centre.y, centre.z, max(e.dimensions) / 2))
    f.write(struct.pack("<3f", *JAW))
    f.write(struct.pack("<i", n))
    q = np.round(co / 0.0001).astype(np.int16)         # positions to a tenth of a millimetre
    qn = np.round(no * 127).astype(np.int8)
    f.write(q.tobytes()); f.write(qn.tobytes())
    f.write(bone_a.astype(np.uint8).tobytes()); f.write(bone_b.astype(np.uint8).tobytes())
    f.write(np.round(weight * 255).astype(np.uint8).tobytes())
    f.write(np.round(np.clip(expr, 0, 1) * 255).astype(np.uint8).tobytes())
    f.write(struct.pack("<i", len(tris)))
    f.write(tris.astype(np.uint16).tobytes())
    f.write(struct.pack("<i", ROOTS))
    f.write(roots.astype(np.float32).tobytes()); f.write(rn.astype(np.float32).tobytes())
    f.write(lengths.astype(np.float32).tobytes())
print("bones", names)
print("wrote", out)
