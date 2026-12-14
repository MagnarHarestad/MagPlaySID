# MagPlaySID's logo as molten iron: the icon - spectrum bars over piano keys on a rounded tile -
# cast in dark magnetic iron with a crust of iron clay, split by a rift that glows with the fire
# inside, lava running out of it down the keys and pooling on the ground. Cycles, on the GPU.
#
#   blender -b --factory-startup --python 3d-objects/make-logo-molten.py -- <out folder> [samples] [size] [layers]
#
# Writes logo-molten.png (and logo-molten.blend) to the folder. With "layers", the Molten meter's
# pictures instead, 16:9 and [size] wide: molten-hot.jpg (glowing), molten-cold.jpg (the lava's light
# off), molten-ids.png (red: which part, 1-9 the bars, 10-16 the white keys, 17-21 the black, 22 the
# lava, 23 the rift, each /24; green: how far up its part) and molten-rift.txt (the rift on the picture).
import math
import random
import sys

import bmesh
import bpy
from mathutils import Vector

args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
out = args[0] if args else "."
samples = int(args[1]) if len(args) > 1 else 256
size = int(args[2]) if len(args) > 2 else 1024
random.seed(7)

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene

# The icon's own measures, in its 512-pixel picture, to Blender units: the tile is 2 across.
S = 2.0 / 512.0
def px(x): return (x - 256) * S
def pz(y): return (256 - y) * S

FRONT = -0.2          # the tile's face, towards the camera (the tile is 0.4 thick)


# --- materials -------------------------------------------------------------------------------

def nodes_of(mat):
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    return nt, nt.nodes, nt.links


def iron_clay(name="Iron clay", clay_from=0.53, clay_to=0.62, iron_grey=0.10, iron_rough=0.3, pitting=0.18):
    """Dark cast iron, a crust of rusty clay over some of it, the surface pitted."""
    mat = bpy.data.materials.new(name)
    nt, n, l = nodes_of(mat)
    outp = n.new("ShaderNodeOutputMaterial")
    coord = n.new("ShaderNodeTexCoord")
    crust = n.new("ShaderNodeTexNoise"); crust.inputs["Scale"].default_value = 2.6; crust.inputs["Detail"].default_value = 12; crust.inputs["Roughness"].default_value = 0.62
    l.new(coord.outputs["Object"], crust.inputs["Vector"])
    ramp = n.new("ShaderNodeValToRGB")
    ramp.color_ramp.elements[0].position = clay_from; ramp.color_ramp.elements[1].position = clay_to
    l.new(crust.outputs["Fac"], ramp.inputs["Fac"])
    iron = n.new("ShaderNodeBsdfPrincipled")
    iron.inputs["Base Color"].default_value = (iron_grey, iron_grey * 1.05, iron_grey * 1.15, 1); iron.inputs["Metallic"].default_value = 1.0; iron.inputs["Roughness"].default_value = iron_rough
    clay = n.new("ShaderNodeBsdfPrincipled")
    clay.inputs["Base Color"].default_value = (0.20, 0.085, 0.04, 1); clay.inputs["Metallic"].default_value = 0.0; clay.inputs["Roughness"].default_value = 0.92
    # The clay's own colour varies, from brown to a darker red-black.
    tint = n.new("ShaderNodeTexNoise"); tint.inputs["Scale"].default_value = 9; tint.inputs["Detail"].default_value = 6
    l.new(coord.outputs["Object"], tint.inputs["Vector"])
    tint_ramp = n.new("ShaderNodeValToRGB")
    tint_ramp.color_ramp.elements[0].color = (0.03, 0.016, 0.012, 1); tint_ramp.color_ramp.elements[1].color = (0.16, 0.07, 0.035, 1)
    l.new(tint.outputs["Fac"], tint_ramp.inputs["Fac"])
    l.new(tint_ramp.outputs["Color"], clay.inputs["Base Color"])
    mix = n.new("ShaderNodeMixShader")
    l.new(ramp.outputs["Color"], mix.inputs["Fac"])
    l.new(iron.outputs["BSDF"], mix.inputs[1])
    l.new(clay.outputs["BSDF"], mix.inputs[2])
    # Pits and lumps: a bump from fine noise, stronger in the clay.
    pits = n.new("ShaderNodeTexNoise"); pits.inputs["Scale"].default_value = 24; pits.inputs["Detail"].default_value = 8
    l.new(coord.outputs["Object"], pits.inputs["Vector"])
    bump = n.new("ShaderNodeBump"); bump.inputs["Strength"].default_value = pitting; bump.inputs["Distance"].default_value = 0.02
    l.new(pits.outputs["Fac"], bump.inputs["Height"])
    l.new(bump.outputs["Normal"], iron.inputs["Normal"])
    l.new(bump.outputs["Normal"], clay.inputs["Normal"])
    l.new(mix.outputs["Shader"], outp.inputs["Surface"])
    return mat


def molten(name, strength, crust_from, crust_to, scale=6.0):
    """Lava: bright cracks of yellow and orange between plates of dark, cooling crust."""
    mat = bpy.data.materials.new(name)
    nt, n, l = nodes_of(mat)
    outp = n.new("ShaderNodeOutputMaterial")
    coord = n.new("ShaderNodeTexCoord")
    vor = n.new("ShaderNodeTexVoronoi"); vor.feature = "DISTANCE_TO_EDGE"; vor.inputs["Scale"].default_value = scale
    warp = n.new("ShaderNodeTexNoise"); warp.inputs["Scale"].default_value = 3; warp.inputs["Detail"].default_value = 4
    l.new(coord.outputs["Object"], warp.inputs["Vector"])
    add = n.new("ShaderNodeVectorMath"); add.operation = "ADD"
    l.new(coord.outputs["Object"], add.inputs[0]); l.new(warp.outputs["Color"], add.inputs[1])
    l.new(add.outputs["Vector"], vor.inputs["Vector"])
    heat = n.new("ShaderNodeValToRGB")
    heat.color_ramp.elements[0].position = crust_from; heat.color_ramp.elements[0].color = (1, 1, 1, 1)
    heat.color_ramp.elements[1].position = crust_to; heat.color_ramp.elements[1].color = (0, 0, 0, 1)
    l.new(vor.outputs["Distance"], heat.inputs["Fac"])
    glow_col = n.new("ShaderNodeValToRGB")
    e = glow_col.color_ramp.elements
    e[0].position = 0.0; e[0].color = (0.6, 0.05, 0.0, 1)
    e[1].position = 1.0; e[1].color = (1.0, 0.85, 0.35, 1)
    mid = glow_col.color_ramp.elements.new(0.5); mid.color = (1.0, 0.32, 0.02, 1)
    l.new(heat.outputs["Color"], glow_col.inputs["Fac"])
    emit = n.new("ShaderNodeEmission"); emit.inputs["Strength"].default_value = strength
    l.new(glow_col.outputs["Color"], emit.inputs["Color"])
    crust = n.new("ShaderNodeBsdfPrincipled")
    crust.inputs["Base Color"].default_value = (0.03, 0.012, 0.008, 1); crust.inputs["Roughness"].default_value = 0.85
    mix = n.new("ShaderNodeMixShader")
    l.new(heat.outputs["Color"], mix.inputs["Fac"])
    l.new(crust.outputs["BSDF"], mix.inputs[1])
    l.new(emit.outputs["Emission"], mix.inputs[2])
    l.new(mix.outputs["Shader"], outp.inputs["Surface"])
    return mat


def glow(name, colour, strength):
    mat = bpy.data.materials.new(name)
    nt, n, l = nodes_of(mat)
    outp = n.new("ShaderNodeOutputMaterial")
    emit = n.new("ShaderNodeEmission"); emit.inputs["Color"].default_value = colour; emit.inputs["Strength"].default_value = strength
    l.new(emit.outputs["Emission"], outp.inputs["Surface"])
    return mat


def stone():
    mat = bpy.data.materials.new("Ground")
    nt, n, l = nodes_of(mat)
    outp = n.new("ShaderNodeOutputMaterial")
    b = n.new("ShaderNodeBsdfPrincipled")
    b.inputs["Base Color"].default_value = (0.008, 0.007, 0.008, 1); b.inputs["Roughness"].default_value = 0.75
    noise = n.new("ShaderNodeTexNoise"); noise.inputs["Scale"].default_value = 14; noise.inputs["Detail"].default_value = 10
    bump = n.new("ShaderNodeBump"); bump.inputs["Strength"].default_value = 0.4
    l.new(noise.outputs["Fac"], bump.inputs["Height"]); l.new(bump.outputs["Normal"], b.inputs["Normal"])
    l.new(b.outputs["BSDF"], outp.inputs["Surface"])
    return mat


IRON = iron_clay()
# The bars and keys worn smooth and brighter, as cast iron rubbed: they stand out from the crusty tile.
POLISHED = iron_clay("Worn iron", 0.66, 0.74, 0.28, 0.2, 0.06)
LAVA = molten("Lava", 9.0, 0.0, 0.09)
KEY_LAVA = molten("Molten key", 6.0, 0.0, 0.14, scale=9.0)
RIFT = molten("Rift", 9.0, 0.0, 0.16, scale=11.0)
SPARK = glow("Spark", (1.0, 0.55, 0.12, 1), 40.0)


# --- shapes ----------------------------------------------------------------------------------

def solid(name, outline, y0, y1, material, bevel=0.0):
    """A shape drawn in the front view (x, z), as deep as from y0 to y1."""
    mesh = bpy.data.meshes.new(name)
    bm = bmesh.new()
    front = [bm.verts.new((x, y0, z)) for x, z in outline]
    back = [bm.verts.new((x, y1, z)) for x, z in outline]
    bm.faces.new(front[::-1] if y0 < y1 else front)
    bm.faces.new(back if y0 < y1 else back[::-1])
    k = len(outline)
    for i in range(k):
        j = (i + 1) % k
        bm.faces.new((front[i], front[j], back[j], back[i]) if y0 < y1 else (front[i], back[i], back[j], front[j]))
    bm.normal_update()
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new(name, mesh)
    scene.collection.objects.link(obj)
    obj.data.materials.append(material)
    if bevel > 0:
        m = obj.modifiers.new("Bevel", "BEVEL"); m.width = bevel; m.segments = 3; m.limit_method = "ANGLE"
    return obj


def rounded_rect(x0, z0, x1, z1, r, steps=10):
    pts = []
    for cx, cz, a0 in ((x1 - r, z1 - r, 0), (x0 + r, z1 - r, 90), (x0 + r, z0 + r, 180), (x1 - r, z0 + r, 270)):
        for s in range(steps + 1):
            a = math.radians(a0 + 90 * s / steps)
            pts.append((cx + r * math.cos(a), cz + r * math.sin(a)))
    return pts


parts = []
# The tile: rounded like the icon, standing on the ground.
tile = solid("Tile", rounded_rect(-1, -1, 1, 1, 0.36), FRONT, -FRONT, IRON, bevel=0.035)
parts.append(tile)

# The spectrum's bars.
bars = [(90, 173), (132, 120), (173, 157), (214, 88), (256, 139), (297, 189), (338, 108), (380, 166), (421, 207)]
for i, (cx, top) in enumerate(bars):
    w = 30
    parts.append(solid(f"Bar {i}", rounded_rect(px(cx - w / 2), pz(300), px(cx + w / 2), pz(top), 0.035, 4), FRONT - 0.13, FRONT + 0.05, POLISHED, bevel=0.012))

# The keys: seven white, five black; the third white key, the fifth and a black key molten, as the
# icon's coloured keys.
for i in range(7):
    x0 = 74 + i * 53
    mat = KEY_LAVA if i in (2, 4) else POLISHED
    parts.append(solid(f"Key {i}", rounded_rect(px(x0), pz(440), px(x0 + 48), pz(330), 0.025, 4), FRONT - 0.07, FRONT + 0.05, mat, bevel=0.01))
for k, edge in enumerate((1, 2, 4, 5, 6)):
    cx = 74 + edge * 53 - 2.5
    mat = KEY_LAVA if k == 3 else IRON
    parts.append(solid(f"Black key {k}", rounded_rect(px(cx - 14), pz(395), px(cx + 14), pz(330), 0.02, 3), FRONT - 0.14, FRONT - 0.02, mat, bevel=0.01))

# The rift: a jagged wedge cut from the top down through the bars, open widest in the middle, its
# walls and floor glowing - the cutter's own material, carried onto the faces it makes.
path = [(0.50, 1.12, 0.07), (0.41, 0.84, 0.12), (0.47, 0.63, 0.17), (0.30, 0.43, 0.22), (0.35, 0.26, 0.24),
        (0.16, 0.10, 0.22), (0.21, -0.01, 0.17), (0.03, -0.15, 0.11), (-0.03, -0.28, 0.04)]
left, right = [], []
for i, (x, z, w) in enumerate(path):
    a = path[max(0, i - 1)]; b = path[min(len(path) - 1, i + 1)]
    d = Vector((b[0] - a[0], b[1] - a[1])).normalized()
    nrm = Vector((-d.y, d.x))
    jag = random.uniform(-0.25, 0.25) * w
    left.append((x + nrm.x * (w / 2 + jag), z + nrm.y * (w / 2 + jag)))
    right.append((x - nrm.x * (w / 2 - jag), z - nrm.y * (w / 2 - jag)))
rift = solid("Rift cutter", left + right[::-1], FRONT - 0.4, 0.06, RIFT)
rift.hide_render = True
rift.hide_viewport = True
for part in parts:
    m = part.modifiers.new("Rift", "BOOLEAN")
    m.operation = "DIFFERENCE"; m.solver = "EXACT"; m.object = rift
    m.material_mode = "TRANSFER"

# The fire inside, seen through the rift: lights along it, warming its edges.
for i, (x, z, w) in enumerate(path[1:-1]):
    bpy.ops.object.light_add(type="POINT", location=(x, FRONT - 0.05, z))
    lamp = bpy.context.object
    lamp.data.energy = 25 + 40 * w / 0.24
    lamp.data.color = (1.0, 0.45, 0.12)
    lamp.data.shadow_soft_size = 0.04
    lamp["lava light"] = True

# The lava: out of the rift's foot, down over the keys and the tile's face, off its edge and into a
# pool on the ground - metaballs, made a mesh.
mb = bpy.data.metaballs.new("Lava flow")
mb.resolution = 0.012
mb.render_resolution = 0.008
mb.threshold = 0.6
flow = [(-0.03, -0.25), (-0.035, -0.32), (-0.02, -0.42), (-0.045, -0.52), (-0.03, -0.62), (-0.05, -0.72), (-0.035, -0.82), (-0.06, -0.92), (-0.05, -0.99)]
for i, (x, z) in enumerate(flow):
    # Over the keys it lies on their faces, below them on the tile's.
    y = FRONT - (0.10 if -0.74 < z < -0.27 else 0.035)
    el = mb.elements.new(type="ELLIPSOID")
    el.co = (x, y, z)
    el.radius = 0.15 + 0.03 * random.random()
    el.size_x, el.size_y, el.size_z = 0.6, 0.42, 0.9
    el.stiffness = 2.0
for i in range(14):
    a = random.uniform(0, 2 * math.pi); r = random.uniform(0.0, 0.42)
    el = mb.elements.new(type="ELLIPSOID")
    el.co = (-0.05 + r * math.cos(a) * 1.3, -0.62 + r * math.sin(a) * 0.55, -1.0)
    el.radius = 0.24 + 0.08 * random.random()
    el.size_x, el.size_y, el.size_z = 1.2, 0.9, 0.16
    el.stiffness = 1.6
flow_obj = bpy.data.objects.new("Lava flow", mb)
scene.collection.objects.link(flow_obj)
flow_obj.data.materials.append(LAVA)
bpy.ops.object.select_all(action="DESELECT")
bpy.context.view_layer.objects.active = flow_obj
flow_obj.select_set(True)
bpy.ops.object.convert(target="MESH")
lava = bpy.context.object
bpy.ops.object.shade_smooth()
# The pool lights the tile's foot and the ground.
bpy.ops.object.light_add(type="POINT", location=(-0.05, -0.75, -0.85))
pool_lamp = bpy.context.object
pool_lamp.data.energy = 60; pool_lamp.data.color = (1.0, 0.4, 0.1); pool_lamp.data.shadow_soft_size = 0.3
pool_lamp["lava light"] = True

# Sparks rising out of the rift.
for i in range(30):
    t = random.random()
    x, z, w = path[int(t * (len(path) - 3))]
    bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=1, radius=random.uniform(0.006, 0.016),
                                          location=(x + random.gauss(0, 0.18), FRONT - random.uniform(0.05, 0.5), z + random.uniform(0.05, 0.6)))
    bpy.context.object.data.materials.append(SPARK)
    bpy.context.object["spark"] = True

# The ground.
bpy.ops.mesh.primitive_plane_add(size=30, location=(0, 0, -1.0))
bpy.context.object.data.materials.append(stone())

# --- light, camera, render -------------------------------------------------------------------

world = bpy.data.worlds.new("Night")
scene.world = world
world.use_nodes = True
world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.004, 0.005, 0.009, 1)
world.node_tree.nodes["Background"].inputs["Strength"].default_value = 1.0

def area(name, loc, rot, energy, colour, size):
    bpy.ops.object.light_add(type="AREA", location=loc, rotation=rot)
    lamp = bpy.context.object
    lamp.name = name
    lamp.data.energy = energy; lamp.data.color = colour; lamp.data.size = size
    return lamp

# A cold light from above and behind for the iron's edges, a little from the front for its face.
area("Rim", (-2.5, 3.0, 4.0), (math.radians(-40), math.radians(-30), 0), 700, (0.55, 0.7, 1.0), 3)
area("Key", (2.5, -3.5, 3.2), (math.radians(45), 0, math.radians(35)), 420, (0.75, 0.82, 1.0), 2)
area("Fill", (-4.0, -3.5, 0.5), (math.radians(80), 0, math.radians(-50)), 60, (1.0, 0.8, 0.7), 4)

bpy.ops.object.camera_add(location=(1.25, -6.2, 0.35))
cam = bpy.context.object
scene.camera = cam
cam.data.lens = 72
target = Vector((0.02, 0.0, -0.02))
cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()

scene.render.engine = "CYCLES"
prefs = bpy.context.preferences.addons["cycles"].preferences
for kind in ("OPTIX", "CUDA"):
    try:
        prefs.compute_device_type = kind
        prefs.get_devices()
        if any(d.type == kind for d in prefs.devices):
            for d in prefs.devices:
                d.use = d.type == kind
            scene.cycles.device = "GPU"
            print("render on", kind)
            break
    except TypeError:
        continue
scene.cycles.samples = samples
scene.cycles.use_denoising = True
scene.render.resolution_x = scene.render.resolution_y = size
scene.render.resolution_percentage = 100
scene.view_settings.view_transform = "Filmic"
scene.view_settings.look = "Medium High Contrast"
scene.render.image_settings.file_format = "PNG"

# A glow round what is brightest.
scene.use_nodes = True
ct = scene.node_tree
ct.nodes.clear()
rl = ct.nodes.new("CompositorNodeRLayers")
glare = ct.nodes.new("CompositorNodeGlare"); glare.glare_type = "FOG_GLOW"; glare.threshold = 1.0; glare.size = 8; glare.mix = -0.55
comp = ct.nodes.new("CompositorNodeComposite")
ct.links.new(rl.outputs["Image"], glare.inputs["Image"])
ct.links.new(glare.outputs["Image"], comp.inputs["Image"])

import os
os.makedirs(out, exist_ok=True)


def layers():
    """The Molten meter's pictures: hot, cold and the map of the parts, 16:9."""
    from bpy_extras.object_utils import world_to_camera_view
    scene.render.resolution_x = size
    scene.render.resolution_y = size * 9 // 16
    cam.data.sensor_fit = "VERTICAL"
    cam.data.sensor_height = 36
    for o in scene.objects:
        if o.get("spark"):
            o.hide_render = True
    scene.render.image_settings.file_format = "JPEG"
    scene.render.image_settings.quality = 90
    scene.render.filepath = os.path.join(out, "molten-hot.jpg")
    bpy.ops.render.render(write_still=True)
    # Cold: the lava, the rift and the molten keys give no light.
    for mat in (LAVA, KEY_LAVA, RIFT):
        for node in mat.node_tree.nodes:
            if node.type == "EMISSION":
                node.inputs["Strength"].default_value = 0.0
    for o in scene.objects:
        if o.get("lava light"):
            o.data.energy = 0.0
    scene.render.filepath = os.path.join(out, "molten-cold.jpg")
    bpy.ops.render.render(write_still=True)

    # The map: each part's number in red, how far up it in green, raw, unfiltered, nothing lit.
    def id_material(name, red=None):
        mat = bpy.data.materials.new(name)
        nt, n, l = nodes_of(mat)
        outp = n.new("ShaderNodeOutputMaterial")
        emit = n.new("ShaderNodeEmission"); emit.inputs["Strength"].default_value = 1.0
        rgb = n.new("ShaderNodeCombineRGB")
        if red is None:
            attr = n.new("ShaderNodeAttribute"); attr.attribute_type = "OBJECT"; attr.attribute_name = "part"
            l.new(attr.outputs["Fac"], rgb.inputs["R"])
        else:
            rgb.inputs["R"].default_value = red
        coord = n.new("ShaderNodeTexCoord")
        sep = n.new("ShaderNodeSeparateXYZ")
        l.new(coord.outputs["Generated"], sep.inputs["Vector"])
        l.new(sep.outputs["Z"], rgb.inputs["G"])
        l.new(rgb.outputs["Image"], emit.inputs["Color"])
        l.new(emit.outputs["Emission"], outp.inputs["Surface"])
        return mat

    part_mat = id_material("Part")
    black = glow("Nothing", (0, 0, 0, 1), 0.0)
    numbered = {f"Bar {i}": 1 + i for i in range(9)}
    numbered.update({f"Key {i}": 10 + i for i in range(7)})
    numbered.update({f"Black key {k}": 17 + k for k in range(5)})
    for o in scene.objects:
        if o.type != "MESH":
            continue
        if o.name in numbered:
            o["part"] = numbered[o.name] / 24.0
            o.data.materials[0] = part_mat
        elif o is lava:
            o["part"] = 22 / 24.0
            o.data.materials[0] = part_mat
        elif o is not rift:
            for i in range(len(o.data.materials)):
                o.data.materials[i] = black
    # The rift's walls are the cutter's material, carried onto every part it cuts.
    nt, n, l = nodes_of(RIFT)
    outp = n.new("ShaderNodeOutputMaterial")
    emit = n.new("ShaderNodeEmission"); emit.inputs["Color"].default_value = (23 / 24.0, 0.5, 0, 1); emit.inputs["Strength"].default_value = 1.0
    l.new(emit.outputs["Emission"], outp.inputs["Surface"])
    world.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.0
    scene.use_nodes = False
    scene.view_settings.view_transform = "Raw"
    scene.view_settings.look = "None"
    scene.render.dither_intensity = 0.0
    scene.cycles.samples = 1
    scene.cycles.use_denoising = False
    scene.cycles.filter_width = 0.01
    scene.cycles.max_bounces = 0
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGB"
    scene.render.filepath = os.path.join(out, "molten-ids.png")
    bpy.ops.render.render(write_still=True)

    # Where the rift lies on the picture, in pixels from its top left, top to bottom.
    w, h = scene.render.resolution_x, scene.render.resolution_y
    with open(os.path.join(out, "molten-rift.txt"), "w") as f:
        for x, z, width in path:
            v = world_to_camera_view(scene, cam, Vector((x, FRONT, z)))
            f.write(f"{v.x * w:.1f} {(1 - v.y) * h:.1f} {width:.3f}\n")
    print("wrote layers to", out)


if len(args) > 3 and args[3] == "layers":
    layers()
    sys.exit(0)

scene.render.filepath = os.path.join(out, "logo-molten.png")
bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(os.path.join(out, "logo-molten.blend")))
bpy.ops.render.render(write_still=True)
print("wrote", scene.render.filepath)
