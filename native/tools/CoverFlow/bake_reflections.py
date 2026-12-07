"""Run with Blender: blender -b -t 8 -P bake_reflections.py -- OUTPUT_DIR COVER [COVER ...].

Exports bare and wrapped GLBs and bakes matching Recent-row textures from their
round-tripped meshes. Copy the v1 directory to RetroHub's coverflow-reflections.
"""

import argparse
import hashlib
import math
from pathlib import Path
import struct
import sys
import tempfile
import zlib

import bpy
from mathutils import Vector
import numpy as np


def material(name, color, roughness, alpha=1):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    shader = mat.node_tree.nodes.get('Principled BSDF')
    shader.inputs['Base Color'].default_value = (*color, 1)
    shader.inputs['Roughness'].default_value = roughness
    shader.inputs['Alpha'].default_value = alpha
    return mat, shader


def mesh(name, vertices, faces, mat):
    geometry = bpy.data.meshes.new(name)
    geometry.from_pydata(vertices, [], faces)
    geometry.update()
    obj = bpy.data.objects.new(name, geometry)
    bpy.context.scene.collection.objects.link(obj)
    geometry.materials.append(mat)
    return obj


def add_film():
    film, shader = material('Clear wrapping film', (.9, .95, 1), .19, .036)
    shader.inputs['Coat Weight'].default_value = .6
    shader.inputs['Coat Roughness'].default_value = .18
    seam, _ = material('Folded film', (.83, .9, 1), .3, .26)
    vertices, quads = [], []
    columns, rows = 20, 30
    for row in range(rows + 1):
        z = row * 3 / rows
        for col in range(columns + 1):
            x = -1 + col * 2 / columns
            edge = max(abs(x), abs(z - 1.5) / 1.5) ** 5
            y = -.091 + .006 * edge * math.sin(35 * x + 18 * z)
            vertices.append((x, y, z))
            if row and col:
                i = row * (columns + 1) + col
                quads.append((i - columns - 2, i - columns - 1, i, i - 1))
    surface = mesh('Tensioned clear film', vertices, quads, film)
    for polygon in surface.data.polygons:
        polygon.use_smooth = True

    vertices, quads = [], []
    for corner in (-1, 1):
        for fold in range(6):
            start = len(vertices)
            for step in range(13):
                t = step / 12
                x = corner * (.985 - t * (.12 + fold * .045))
                z = 1.5 + corner * (1.45 - .038 * fold - t * (.06 + .014 * fold) + .016 * math.sin(t * 8))
                width = .0015 + .006 * math.sin(math.pi * t)
                vertices.extend(((x, -.103, z - width), (x, -.103, z + width)))
                if step:
                    i = start + step * 2
                    quads.append((i - 2, i, i + 1, i - 1))
    mesh('Corner folds in the film', vertices, quads, seam)


def export_case(path, destination, wrapped):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    shell, _ = material('Graphite plastic case', (.035, .043, .062), .31)
    bpy.ops.mesh.primitive_cube_add(size=1, location=(0, 0, 1.5))
    body = bpy.context.object
    body.name = 'Game case'
    body.scale = (2, .12, 3)
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    bevel = body.modifiers.new('Rounded case edges', 'BEVEL')
    bevel.width, bevel.segments = .025, 3
    body.data.materials.append(shell)

    cover, shader = material('Game cover artwork', (1, 1, 1), .46)
    tex = cover.node_tree.nodes.new('ShaderNodeTexImage')
    tex.image = bpy.data.images.load(str(path))
    cover.node_tree.links.new(tex.outputs['Color'], shader.inputs['Base Color'])
    face = mesh('Printed cover', [(-.971, -.063, .029), (.971, -.063, .029),
                (.971, -.063, 2.971), (-.971, -.063, 2.971)], [(0, 1, 2, 3)], cover)
    uv = face.data.uv_layers.new()
    for corner, coords in enumerate(((0, 0), (1, 0), (1, 1), (0, 1))):
        uv.data[corner].uv = coords
    if wrapped:
        add_film()
    bpy.ops.export_scene.gltf(filepath=str(destination), export_format='GLB',
                              export_apply=True, export_animations=False)


def setup_cycles(scene):
    scene.render.engine = 'CYCLES'
    scene.cycles.samples = 38
    scene.cycles.use_denoising = True
    scene.cycles.max_bounces = 5
    scene.cycles.transparent_max_bounces = 8
    scene.render.resolution_percentage = 100
    scene.view_settings.view_transform = 'Standard'
    try:
        prefs = bpy.context.preferences.addons['cycles'].preferences
        prefs.compute_device_type = 'CUDA'
        prefs.refresh_devices()
        if any(device.type == 'CUDA' for device in prefs.devices):
            for device in prefs.devices:
                device.use = device.type == 'CUDA'
            scene.cycles.device = 'GPU'
    except (KeyError, RuntimeError, TypeError):
        pass


def aim(obj, target):
    obj.rotation_euler = (Vector(target) - obj.location).to_track_quat('-Z', 'Y').to_euler()


def camera(scene, location, target, scale):
    bpy.ops.object.camera_add(location=location)
    cam = bpy.context.object
    cam.data.type = 'ORTHO'
    cam.data.ortho_scale = scale
    aim(cam, target)
    scene.camera = cam
    return cam


def floor_material():
    mat = bpy.data.materials.new('Fading polished floor')
    mat.use_nodes = True
    nodes, links = mat.node_tree.nodes, mat.node_tree.links
    nodes.clear()
    output = nodes.new('ShaderNodeOutputMaterial')
    gloss = nodes.new('ShaderNodeBsdfAnisotropic')
    black = nodes.new('ShaderNodeEmission')
    black.inputs['Color'].default_value = (0, 0, 0, 1)
    xyz = nodes.new('ShaderNodeSeparateXYZ')
    links.new(nodes.new('ShaderNodeNewGeometry').outputs['Position'], xyz.inputs[0])

    def range_for(near, far):
        span = nodes.new('ShaderNodeMapRange')
        span.interpolation_type = 'SMOOTHSTEP'
        span.inputs['From Min'].default_value = -10.4
        span.inputs['From Max'].default_value = .12
        span.inputs['To Min'].default_value = far
        span.inputs['To Max'].default_value = near
        links.new(xyz.outputs['Y'], span.inputs['Value'])
        return span.outputs['Result']

    links.new(range_for(.10, .29), gloss.inputs['Roughness'])
    mix = nodes.new('ShaderNodeMixShader')
    links.new(range_for(.62, 0), mix.inputs[0])
    links.new(black.outputs[0], mix.inputs[1])
    links.new(gloss.outputs[0], mix.inputs[2])
    links.new(mix.outputs[0], output.inputs['Surface'])
    return mat


def render_pixels(scene, path):
    scene.render.filepath = str(path)
    scene.render.image_settings.file_format = 'OPEN_EXR'
    scene.render.image_settings.color_mode = 'RGB'
    scene.render.image_settings.color_depth = '16'
    bpy.ops.render.render(write_still=True)
    image = bpy.data.images.load(str(path))
    pixels = np.empty(len(image.pixels), dtype=np.float32)
    image.pixels.foreach_get(pixels)
    bpy.data.images.remove(image)
    return pixels.reshape(scene.render.resolution_y, scene.render.resolution_x, 4)[::-1, :, :3]


def write_png(path, rgba):
    height, width, _ = rgba.shape

    def chunk(kind, data):
        return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))

    encoded = (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 6, 0, 0, 0))
               + chunk(b'IDAT', zlib.compress(b''.join(b'\0' + row.tobytes() for row in rgba), 9))
               + chunk(b'IEND', b''))
    temporary = path.with_suffix('.tmp')
    temporary.write_bytes(encoded)
    temporary.replace(path)


def color_reflection(materials):
    for mat in materials:
        shader = mat.node_tree.nodes.get('Principled BSDF')
        color = shader.inputs['Base Color']
        emission = shader.inputs['Emission Color']
        if color.is_linked:
            mat.node_tree.links.new(color.links[0].from_socket, emission)
            shader.inputs['Emission Strength'].default_value = 1
        else:
            emission.default_value = color.default_value
            shader.inputs['Emission Strength'].default_value = .19


def bake(glb, texture, face_texture, mask):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=str(glb))
    scene = bpy.context.scene
    objects = [obj for obj in scene.objects if obj.type == 'MESH']
    if not objects:
        raise ValueError(f'No case meshes imported from {glb}')
    mats = {mat for obj in objects for mat in obj.data.materials if mat is not None}
    setup_cycles(scene)
    scene.world = bpy.data.worlds.new('Bake environment')
    scene.world.use_nodes = True
    ambient = scene.world.node_tree.nodes.get('Background')
    ambient.inputs['Strength'].default_value = 0
    scene.render.resolution_x, scene.render.resolution_y = 192, 288
    cam = camera(scene, (0, -17.6, 3.05), (0, -.063, -1.52), 3.18)

    bpy.ops.mesh.primitive_plane_add(size=160)
    floor = bpy.context.object
    floor.data.materials.append(floor_material())
    for obj in objects:
        obj.visible_camera = False

    with tempfile.TemporaryDirectory(dir=texture.parent) as work:
        if mask is None:
            white, shader = material('White reference case', (0, 0, 0), 1)
            shader.inputs['Emission Color'].default_value = (1, 1, 1, 1)
            shader.inputs['Emission Strength'].default_value = 1
            originals = [(obj, list(obj.data.materials)) for obj in objects]
            for obj, _ in originals:
                for index in range(len(obj.data.materials)):
                    obj.data.materials[index] = white
            mask = render_pixels(scene, Path(work) / 'reflection-mask.exr')[:, :, 0]
            for obj, original in originals:
                for index, mat in enumerate(original):
                    obj.data.materials[index] = mat
        color_reflection(mats)
        light = render_pixels(scene, Path(work) / 'reflection.exr')

    # The white reference is the opacity a perfect white case would reflect.
    # Divide the color by it before writing straight alpha for compositing.
    alpha = np.clip(mask, 0, .72)
    linear = np.clip(light / np.maximum(alpha[:, :, None], .009), 0, 1)
    srgb = np.where(linear <= .0031308, 12.92 * linear, 1.055 * linear ** (1 / 2.4) - .055)
    srgb[alpha < .006] = 0
    alpha[alpha < .006] = 0
    rgba = np.rint(np.dstack((srgb, alpha)) * 255).astype(np.uint8)
    if rgba[:, :, 3].max() < 30:
        raise RuntimeError(f'Empty reflection from {glb.name}')
    write_png(texture, rgba)

    if face_texture is not None:
        floor.hide_render = True
        for obj in objects:
            obj.visible_camera = True
        cam.location = (0, -9, 1.5)
        aim(cam, (0, 0, 1.5))
        cam.data.ortho_scale = 3
        ambient.inputs['Color'].default_value = (.62, .72, 1, 1)
        ambient.inputs['Strength'].default_value = .12
        data = bpy.data.lights.new('Film softbox', 'AREA')
        data.energy, data.size = 220, 4.2
        light = bpy.data.objects.new(data.name, data)
        scene.collection.objects.link(light)
        light.location = (-2.2, -3.8, 4.8)
        aim(light, (0, 0, 1.4))
        # Preserve the print brightness from the original texture.
        for mat in mats:
            shader = mat.node_tree.nodes.get('Principled BSDF')
            if shader.inputs['Base Color'].is_linked:
                shader.inputs['Emission Strength'].default_value = .70
        scene.render.resolution_x, scene.render.resolution_y = 256, 384
        scene.render.filepath = str(face_texture)
        scene.render.image_settings.file_format = 'JPEG'
        scene.render.image_settings.color_mode = 'RGB'
        scene.render.image_settings.color_depth = '8'
        scene.render.image_settings.quality = 88
        bpy.ops.render.render(write_still=True)
    return mask


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument('output', type=Path)
    cli.add_argument('covers', type=Path, nargs='+')
    args = cli.parse_args(sys.argv[sys.argv.index('--') + 1:])
    models, images = args.output.resolve() / 'glb', args.output.resolve() / 'v1'
    models.mkdir(parents=True, exist_ok=True)
    images.mkdir(parents=True, exist_ok=True)
    mask = None
    for path in args.covers:
        identity = hashlib.sha256(path.read_bytes()).hexdigest()
        for wrapped in (False, True):
            stem = identity + ('-wrapped' if wrapped else '')
            model, reflection = models / (stem + '.glb'), images / (stem + '.png')
            face = images / (stem + '-face.jpg') if wrapped else None
            export_case(path.resolve(), model, wrapped)
            mask = bake(model, reflection, face, mask)
            print(f'Baked {path.name} -> {model.name}, {reflection.name}', flush=True)


if __name__ == '__main__':
    main()
