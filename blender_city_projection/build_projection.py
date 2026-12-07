import bpy
import bmesh
import math
import os
from mathutils import Vector, Matrix

# ==============================================================================
# Configuration
# ==============================================================================
SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
IMAGE_PATH = os.path.join(SCRIPT_DIR, "cityscape.jpg")
BLEND_OUT = os.path.join(SCRIPT_DIR, "cityscape_3d_projection.blend")
RENDER_DIR = os.environ.get("VERIFY_RENDER_DIR", "")

IMG_W = 1024
IMG_H = 571
CAM_Z = 36.0          # Camera height in meters (~11 stories)
CAM_LENS = 35.0       # 35mm architectural lens
CAM_SENSOR_W = 36.0
HORIZON_V = 0.465     # Measured horizon line (0=bottom, 1=top)
SHIFT_Y = (0.5 - HORIZON_V) * (IMG_H / IMG_W)


# ==============================================================================
# Helpers
# ==============================================================================
def clear_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def get_or_create_collection(name, parent=None):
    if name in bpy.data.collections:
        return bpy.data.collections[name]
    col = bpy.data.collections.new(name)
    if parent is None:
        bpy.context.scene.collection.children.link(col)
    else:
        parent.children.link(col)
    return col


def link_to_collection(obj, col):
    for c in list(obj.users_collection):
        c.objects.unlink(obj)
    col.objects.link(obj)


def setup_render_settings(scene):
    scene.render.resolution_x = IMG_W
    scene.render.resolution_y = IMG_H
    scene.render.resolution_percentage = 100
    scene.render.pixel_aspect_x = 1.0
    scene.render.pixel_aspect_y = 1.0
    # EEVEE Next in Blender 4.5 (fallback safely if older)
    try:
        scene.render.engine = 'BLENDER_EEVEE_NEXT'
    except TypeError:
        scene.render.engine = 'BLENDER_EEVEE'
    # Keep Standard view transform so projected image colors match 1:1
    scene.view_settings.view_transform = 'Standard'
    scene.view_settings.look = 'None'
    scene.view_settings.exposure = 0.0
    scene.view_settings.gamma = 1.0
    scene.frame_start = 1
    scene.frame_end = 120
    scene.render.fps = 24


def create_projection_camera(scene, col, img):
    cam_data = bpy.data.cameras.new("Cam_Projection")
    cam_data.lens = CAM_LENS
    cam_data.sensor_width = CAM_SENSOR_W
    cam_data.sensor_fit = 'HORIZONTAL'
    cam_data.shift_x = 0.0
    cam_data.shift_y = SHIFT_Y
    cam_data.clip_start = 0.5
    cam_data.clip_end = 5000.0

    # Attach background image for viewport alignment reference
    cam_data.show_background_images = True
    bg = cam_data.background_images.new()
    bg.image = img
    bg.alpha = 0.35
    bg.display_depth = 'FRONT'

    cam_obj = bpy.data.objects.new("Cam_Projection", cam_data)
    cam_obj.location = Vector((0.0, 0.0, CAM_Z))
    cam_obj.rotation_euler = (math.pi / 2.0, 0.0, 0.0)
    link_to_collection(cam_obj, col)

    # Lock projection camera transforms so user doesn't accidentally break projection
    cam_obj.lock_location = (True, True, True)
    cam_obj.lock_rotation = (True, True, True)
    cam_obj.lock_scale = (True, True, True)

    scene.camera = cam_obj
    bpy.context.view_layer.update()
    return cam_obj


def get_frustum_corners_world(cam_obj, scene):
    """Returns (bl, br, tl, tr) world-space points on the camera's view_frame."""
    # Blender's view_frame returns: [top_right, bottom_right, bottom_left, top_left]
    frame = cam_obj.data.view_frame(scene=scene)
    mat = cam_obj.matrix_world
    tr = mat @ frame[0]
    br = mat @ frame[1]
    bl = mat @ frame[2]
    tl = mat @ frame[3]
    return bl, br, tl, tr


def unproject_to_y(cam_obj, corners, u, v, target_y):
    """Unproject normalized screen coords (u in [0,1] L->R, v in [0,1] B->T) to plane Y = target_y."""
    bl, br, tl, tr = corners
    cam_pos = cam_obj.matrix_world.translation
    bottom = bl.lerp(br, u)
    top = tl.lerp(tr, u)
    pt_on_frame = bottom.lerp(top, v)
    ray_dir = pt_on_frame - cam_pos
    t = (target_y - cam_pos.y) / ray_dir.y
    return cam_pos + ray_dir * t


def create_projection_material(img):
    mat = bpy.data.materials.new("Mat_CityProjection")
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    links = mat.node_tree.links
    nodes.clear()

    out_node = nodes.new("ShaderNodeOutputMaterial")
    out_node.location = (400, 0)

    em_node = nodes.new("ShaderNodeEmission")
    em_node.location = (180, 0)
    em_node.inputs["Strength"].default_value = 1.0

    tex_node = nodes.new("ShaderNodeTexImage")
    tex_node.location = (-160, 0)
    tex_node.image = img
    tex_node.extension = 'EXTEND'
    tex_node.interpolation = 'Cubic'

    uv_node = nodes.new("ShaderNodeUVMap")
    uv_node.location = (-380, 0)
    uv_node.uv_map = "UVMap"

    links.new(uv_node.outputs["UV"], tex_node.inputs["Vector"])
    links.new(tex_node.outputs["Color"], em_node.inputs["Color"])
    links.new(em_node.outputs["Emission"], out_node.inputs["Surface"])
    return mat


def create_sky_material():
    """Clean overcast sky gradient matching the photograph's sky tones."""
    mat = bpy.data.materials.new("Mat_SkyBackdrop")
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    links = mat.node_tree.links
    nodes.clear()

    out_node = nodes.new("ShaderNodeOutputMaterial")
    out_node.location = (500, 0)

    em_node = nodes.new("ShaderNodeEmission")
    em_node.location = (300, 0)
    em_node.inputs["Strength"].default_value = 1.0

    ramp = nodes.new("ShaderNodeValToRGB")
    ramp.location = (20, 0)
    ramp.color_ramp.elements[0].position = 0.45
    ramp.color_ramp.elements[0].color = (0.7529, 0.7835, 0.8070, 1.0)  # Exact sampled horizon sky (linear)
    ramp.color_ramp.elements[1].position = 0.95
    ramp.color_ramp.elements[1].color = (0.8228, 0.8469, 0.8879, 1.0)  # Exact sampled upper sky (linear)

    sep = nodes.new("ShaderNodeSeparateXYZ")
    sep.location = (-180, 0)

    tex_coord = nodes.new("ShaderNodeTexCoord")
    tex_coord.location = (-380, 0)

    links.new(tex_coord.outputs["Generated"], sep.inputs["Vector"])
    links.new(sep.outputs["Z"], ramp.inputs["Fac"])
    links.new(ramp.outputs["Color"], em_node.inputs["Color"])
    links.new(em_node.outputs["Emission"], out_node.inputs["Surface"])
    return mat


def setup_projection_modifiers(obj, cam_proj, mat, subsurf_levels=3):
    if not obj.data.uv_layers:
        obj.data.uv_layers.new(name="UVMap")
    obj.data.materials.clear()
    obj.data.materials.append(mat)

    if subsurf_levels > 0:
        sub = obj.modifiers.new(name="Subdivide_For_Projection", type='SUBSURF')
        sub.subdivision_type = 'SIMPLE'
        sub.levels = subsurf_levels
        sub.render_levels = subsurf_levels

    uvp = obj.modifiers.new(name="Camera_UV_Project", type='UV_PROJECT')
    uvp.uv_layer = "UVMap"
    uvp.projector_count = 1
    uvp.projectors[0].object = cam_proj
    uvp.aspect_x = float(IMG_W)
    uvp.aspect_y = float(IMG_H)


def add_building_box(name, col, cam_proj, corners, mat,
                     u_min, u_max, v_min, v_max, y_front, depth,
                     snap_bottom_to_ground=False, subsurf=3):
    """Creates a 3D architectural box whose front face aligns exactly with (u_min..u_max, v_min..v_max) at y_front."""
    p_bl = unproject_to_y(cam_proj, corners, u_min, v_min, y_front)
    p_br = unproject_to_y(cam_proj, corners, u_max, v_min, y_front)
    p_tl = unproject_to_y(cam_proj, corners, u_min, v_max, y_front)
    p_tr = unproject_to_y(cam_proj, corners, u_max, v_max, y_front)

    x0 = p_bl.x
    x1 = p_br.x
    z0 = 0.0 if snap_bottom_to_ground else min(p_bl.z, p_br.z)
    z1 = max(p_tl.z, p_tr.z)
    y0 = y_front
    y1 = y_front + depth

    mesh = bpy.data.meshes.new(name)
    bm = bmesh.new()
    v0 = bm.verts.new((x0, y0, z0))
    v1 = bm.verts.new((x1, y0, z0))
    v2 = bm.verts.new((x1, y0, z1))
    v3 = bm.verts.new((x0, y0, z1))

    v4 = bm.verts.new((x0, y1, z0))
    v5 = bm.verts.new((x1, y1, z0))
    v6 = bm.verts.new((x1, y1, z1))
    v7 = bm.verts.new((x0, y1, z1))

    bm.faces.new((v0, v1, v2, v3))  # Front (-Y)
    bm.faces.new((v5, v4, v7, v6))  # Back (+Y)
    bm.faces.new((v4, v0, v3, v7))  # Left (-X)
    bm.faces.new((v1, v5, v6, v2))  # Right (+X)
    bm.faces.new((v3, v2, v6, v7))  # Top (+Z)
    bm.faces.new((v4, v5, v1, v0))  # Bottom (-Z)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(mesh)
    bm.free()

    obj = bpy.data.objects.new(name, mesh)
    link_to_collection(obj, col)
    setup_projection_modifiers(obj, cam_proj, mat, subsurf_levels=subsurf)
    return obj


def add_spire_pyramid(name, col, cam_proj, corners, mat,
                      u_min, u_max, v_base, u_tip, v_tip, y_front, depth):
    """Creates a 4-sided pyramid/spire aligned to screen-space base and tip."""
    p_bl = unproject_to_y(cam_proj, corners, u_min, v_base, y_front)
    p_br = unproject_to_y(cam_proj, corners, u_max, v_base, y_front)
    p_tip = unproject_to_y(cam_proj, corners, u_tip, v_tip, y_front + depth * 0.5)

    x0, x1 = p_bl.x, p_br.x
    z0 = p_bl.z
    y0, y1 = y_front, y_front + depth

    mesh = bpy.data.meshes.new(name)
    bm = bmesh.new()
    v0 = bm.verts.new((x0, y0, z0))
    v1 = bm.verts.new((x1, y0, z0))
    v2 = bm.verts.new((x1, y1, z0))
    v3 = bm.verts.new((x0, y1, z0))
    vt = bm.verts.new((p_tip.x, y0 + depth * 0.5, p_tip.z))

    bm.faces.new((v0, v1, vt))
    bm.faces.new((v1, v2, vt))
    bm.faces.new((v2, v3, vt))
    bm.faces.new((v3, v0, vt))
    bm.faces.new((v3, v2, v1, v0))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(mesh)
    bm.free()

    obj = bpy.data.objects.new(name, mesh)
    link_to_collection(obj, col)
    setup_projection_modifiers(obj, cam_proj, mat, subsurf_levels=2)
    return obj


def add_water_tower(name, col, cam_proj, corners, mat, u_min, u_max, v_min, v_max, y_pos):
    """Creates an iconic NYC rooftop water tower (cylinder tank + conical roof + support legs)."""
    p_bl = unproject_to_y(cam_proj, corners, u_min, v_min, y_pos)
    p_br = unproject_to_y(cam_proj, corners, u_max, v_min, y_pos)
    p_tl = unproject_to_y(cam_proj, corners, u_min, v_max, y_pos)

    cx = 0.5 * (p_bl.x + p_br.x)
    radius = 0.5 * abs(p_br.x - p_bl.x)
    z_base = p_bl.z
    total_h = abs(p_tl.z - p_bl.z)

    leg_h = total_h * 0.28
    tank_h = total_h * 0.48
    roof_h = total_h * 0.24

    mesh = bpy.data.meshes.new(name)
    bm = bmesh.new()

    # Main wooden tank cylinder
    bmesh.ops.create_cone(
        bm,
        cap_ends=True,
        cap_tris=False,
        segments=16,
        radius1=radius,
        radius2=radius,
        depth=tank_h,
        matrix=Matrix.Translation((cx, y_pos, z_base + leg_h + tank_h * 0.5))
    )
    # Conical roof
    bmesh.ops.create_cone(
        bm,
        cap_ends=True,
        cap_tris=False,
        segments=16,
        radius1=radius * 1.08,
        radius2=0.05,
        depth=roof_h,
        matrix=Matrix.Translation((cx, y_pos, z_base + leg_h + tank_h + roof_h * 0.5))
    )
    # Support base (slightly narrower cylinder/block to catch leg pixels cleanly)
    bmesh.ops.create_cone(
        bm,
        cap_ends=True,
        cap_tris=False,
        segments=8,
        radius1=radius * 0.85,
        radius2=radius * 0.85,
        depth=leg_h,
        matrix=Matrix.Translation((cx, y_pos, z_base + leg_h * 0.5))
    )

    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(mesh)
    bm.free()

    obj = bpy.data.objects.new(name, mesh)
    link_to_collection(obj, col)
    setup_projection_modifiers(obj, cam_proj, mat, subsurf_levels=1)
    return obj


def add_street_ground(col, cam_proj, mat):
    """Creates a subdivided ground/avenue plane at Z = 0."""
    mesh = bpy.data.meshes.new("Street_Ground")
    bm = bmesh.new()
    v0 = bm.verts.new((-380.0, 50.0, 0.0))
    v1 = bm.verts.new((380.0, 50.0, 0.0))
    v2 = bm.verts.new((380.0, 900.0, 0.0))
    v3 = bm.verts.new((-380.0, 900.0, 0.0))
    bm.faces.new((v0, v1, v2, v3))
    bm.to_mesh(mesh)
    bm.free()

    obj = bpy.data.objects.new("Street_Ground", mesh)
    link_to_collection(obj, col)
    setup_projection_modifiers(obj, cam_proj, mat, subsurf_levels=5)
    return obj


def add_sky_backdrop(col, cam_proj, corners, sky_mat):
    """Creates a large overcast sky backdrop plane far behind the skyline."""
    y_sky = 1200.0
    p_bl = unproject_to_y(cam_proj, corners, -0.25, -0.10, y_sky)
    p_br = unproject_to_y(cam_proj, corners, 1.25, -0.10, y_sky)
    p_tl = unproject_to_y(cam_proj, corners, -0.25, 1.25, y_sky)
    p_tr = unproject_to_y(cam_proj, corners, 1.25, 1.25, y_sky)

    mesh = bpy.data.meshes.new("Sky_Backdrop")
    bm = bmesh.new()
    v0 = bm.verts.new(p_bl)
    v1 = bm.verts.new(p_br)
    v2 = bm.verts.new(p_tr)
    v3 = bm.verts.new(p_tl)
    bm.faces.new((v0, v1, v2, v3))
    bm.to_mesh(mesh)
    bm.free()

    obj = bpy.data.objects.new("Sky_Backdrop", mesh)
    link_to_collection(obj, col)
    obj.data.materials.append(sky_mat)
    return obj


def create_animated_camera(scene, col):
    """Creates a cinematic animated render camera with smooth 3D parallax dolly-in."""
    cam_data = bpy.data.cameras.new("Cam_Animated")
    cam_data.lens = CAM_LENS
    cam_data.sensor_width = CAM_SENSOR_W
    cam_data.sensor_fit = 'HORIZONTAL'
    cam_data.shift_x = 0.0
    cam_data.shift_y = SHIFT_Y
    cam_data.clip_start = 0.5
    cam_data.clip_end = 5000.0

    cam_obj = bpy.data.objects.new("Cam_Animated", cam_data)
    link_to_collection(cam_obj, col)

    # Frame 1: Exact match to projection camera
    scene.frame_set(1)
    cam_obj.location = Vector((0.0, 0.0, CAM_Z))
    cam_obj.rotation_euler = (math.pi / 2.0, 0.0, 0.0)
    cam_obj.keyframe_insert(data_path="location", frame=1)
    cam_obj.keyframe_insert(data_path="rotation_euler", frame=1)

    # Frame 60: Mid-flight gentle drift & push-in
    scene.frame_set(60)
    cam_obj.location = Vector((-1.8, 12.0, CAM_Z + 1.8))
    cam_obj.rotation_euler = (math.pi / 2.0 - math.radians(0.6), 0.0, math.radians(-0.6))
    cam_obj.keyframe_insert(data_path="location", frame=60)
    cam_obj.keyframe_insert(data_path="rotation_euler", frame=60)

    # Frame 120: Cinematic dolly-in down the avenue with rich parallax
    scene.frame_set(120)
    cam_obj.location = Vector((-3.2, 24.0, CAM_Z + 3.2))
    cam_obj.rotation_euler = (math.pi / 2.0 - math.radians(1.0), 0.0, math.radians(-1.0))
    cam_obj.keyframe_insert(data_path="location", frame=120)
    cam_obj.keyframe_insert(data_path="rotation_euler", frame=120)

    # Smooth bezier easing
    if cam_obj.animation_data and cam_obj.animation_data.action:
        for fcurve in cam_obj.animation_data.action.fcurves:
            for kp in fcurve.keyframe_points:
                kp.interpolation = 'BEZIER'

    scene.frame_set(1)
    return cam_obj


# ==============================================================================
# Build Scene
# ==============================================================================
def build():
    clear_scene()
    scene = bpy.context.scene
    setup_render_settings(scene)

    # World background: clean overcast grey
    world = bpy.data.worlds.new("World_Overcast")
    scene.world = world
    world.use_nodes = True
    bg_node = world.node_tree.nodes.get("Background")
    if bg_node:
        bg_node.inputs[0].default_value = (0.84, 0.85, 0.86, 1.0)
        bg_node.inputs[1].default_value = 1.0

    # Load and pack source image
    img = bpy.data.images.load(IMAGE_PATH)
    img.pack()

    # Collections
    col_cams = get_or_create_collection("00_Cameras")
    col_ground = get_or_create_collection("01_Street_Ground")
    col_fg = get_or_create_collection("02_Foreground_Buildings")
    col_wt = get_or_create_collection("03_Water_Towers")
    col_mid = get_or_create_collection("04_Midground_Buildings")
    col_sky_mid = get_or_create_collection("05_Skyscrapers_Mid")
    col_sky_far = get_or_create_collection("06_Skyscrapers_Far")
    col_sky = get_or_create_collection("07_Sky_Backdrop")

    cam_proj = create_projection_camera(scene, col_cams, img)
    corners = get_frustum_corners_world(cam_proj, scene)

    proj_mat = create_projection_material(img)
    sky_mat = create_sky_material()

    # 1. Street / Ground
    add_street_ground(col_ground, cam_proj, proj_mat)

    # 2. Foreground Buildings (Y = 72m .. 100m)
    add_building_box("FG_FarLeft_Beige", col_fg, cam_proj, corners, proj_mat,
                     0.000, 0.124, 0.000, 0.174, y_front=76.0, depth=30.0, snap_bottom_to_ground=True)
    add_building_box("FG_Left_LowBrick", col_fg, cam_proj, corners, proj_mat,
                     0.124, 0.275, 0.000, 0.122, y_front=78.0, depth=36.0, snap_bottom_to_ground=True)
    add_building_box("FG_Left_TallBrick", col_fg, cam_proj, corners, proj_mat,
                     0.275, 0.398, 0.000, 0.323, y_front=86.0, depth=38.0, snap_bottom_to_ground=True)
    add_building_box("FG_Right_LowBrick", col_fg, cam_proj, corners, proj_mat,
                     0.528, 0.675, 0.000, 0.088, y_front=78.0, depth=34.0, snap_bottom_to_ground=True)
    add_building_box("FG_Right_TallBrick", col_fg, cam_proj, corners, proj_mat,
                     0.675, 0.818, 0.000, 0.250, y_front=82.0, depth=38.0, snap_bottom_to_ground=True)
    add_building_box("FG_FarRight_Brick", col_fg, cam_proj, corners, proj_mat,
                     0.858, 1.000, 0.000, 0.122, y_front=72.0, depth=30.0, snap_bottom_to_ground=True)
    add_building_box("FG_FarRight_EdgeDark", col_fg, cam_proj, corners, proj_mat,
                     0.942, 1.000, 0.080, 0.315, y_front=98.0, depth=42.0, snap_bottom_to_ground=True)

    # 3. Rooftop Water Towers
    add_water_tower("WaterTower_FG_FarLeft", col_wt, cam_proj, corners, proj_mat,
                    0.097, 0.127, 0.195, 0.285, y_pos=90.0)
    add_water_tower("WaterTower_FG_LeftBrick", col_wt, cam_proj, corners, proj_mat,
                    0.305, 0.335, 0.325, 0.405, y_pos=102.0)
    add_water_tower("WaterTower_FG_RightLow", col_wt, cam_proj, corners, proj_mat,
                    0.618, 0.642, 0.155, 0.235, y_pos=100.0)
    add_water_tower("WaterTower_FG_RightTall_1", col_wt, cam_proj, corners, proj_mat,
                    0.735, 0.760, 0.278, 0.352, y_pos=104.0)
    add_water_tower("WaterTower_FG_RightTall_2", col_wt, cam_proj, corners, proj_mat,
                    0.695, 0.720, 0.312, 0.382, y_pos=112.0)
    add_water_tower("WaterTower_MidFG_Left", col_wt, cam_proj, corners, proj_mat,
                    0.178, 0.205, 0.385, 0.448, y_pos=146.0)
    add_water_tower("WaterTower_MidFG_FarRight_1", col_wt, cam_proj, corners, proj_mat,
                    0.885, 0.908, 0.415, 0.468, y_pos=152.0)
    add_water_tower("WaterTower_MidFG_FarRight_2", col_wt, cam_proj, corners, proj_mat,
                    0.925, 0.950, 0.415, 0.468, y_pos=152.0)

    # 4. Mid-Foreground Buildings (Y = 126m .. 200m)
    add_building_box("MidFG_Left_RedBrick", col_mid, cam_proj, corners, proj_mat,
                     0.098, 0.256, 0.120, 0.375, y_front=128.0, depth=46.0, snap_bottom_to_ground=True)
    add_building_box("MidFG_FarLeft_Beige", col_mid, cam_proj, corners, proj_mat,
                     0.000, 0.082, 0.250, 0.470, y_front=155.0, depth=55.0, snap_bottom_to_ground=True)
    add_building_box("MidFG_Left_AvenueBlock", col_mid, cam_proj, corners, proj_mat,
                     0.398, 0.456, 0.080, 0.358, y_front=135.0, depth=75.0, snap_bottom_to_ground=True)
    add_building_box("MidFG_Right_AvenueBlock1", col_mid, cam_proj, corners, proj_mat,
                     0.525, 0.642, 0.088, 0.255, y_front=132.0, depth=52.0, snap_bottom_to_ground=True)
    add_building_box("MidFG_Right_AvenueBlock2", col_mid, cam_proj, corners, proj_mat,
                     0.525, 0.626, 0.250, 0.415, y_front=185.0, depth=55.0, snap_bottom_to_ground=True)
    add_building_box("MidFG_Right_LowMid", col_mid, cam_proj, corners, proj_mat,
                     0.768, 0.855, 0.240, 0.355, y_front=165.0, depth=55.0, snap_bottom_to_ground=True)
    add_building_box("MidFG_FarRight_BrickBlock", col_mid, cam_proj, corners, proj_mat,
                     0.850, 1.000, 0.160, 0.412, y_front=138.0, depth=56.0, snap_bottom_to_ground=True)

    # 5. Mid-Ground Hero Skyscrapers (Y = 250m .. 340m)
    # Stepped Tan Art Deco Tower (Center-Left)
    add_building_box("Skyscraper_TanArtDeco_Base", col_sky_mid, cam_proj, corners, proj_mat,
                     0.382, 0.482, 0.240, 0.465, y_front=255.0, depth=55.0, snap_bottom_to_ground=True)
    add_building_box("Skyscraper_TanArtDeco_Shaft", col_sky_mid, cam_proj, corners, proj_mat,
                     0.404, 0.462, 0.465, 0.625, y_front=258.0, depth=48.0)
    add_building_box("Skyscraper_TanArtDeco_Tier1", col_sky_mid, cam_proj, corners, proj_mat,
                     0.412, 0.454, 0.625, 0.678, y_front=262.0, depth=38.0)
    add_building_box("Skyscraper_TanArtDeco_Tier2", col_sky_mid, cam_proj, corners, proj_mat,
                     0.420, 0.448, 0.678, 0.718, y_front=266.0, depth=30.0)
    add_building_box("Skyscraper_TanArtDeco_Crown", col_sky_mid, cam_proj, corners, proj_mat,
                     0.428, 0.440, 0.718, 0.748, y_front=270.0, depth=22.0)

    # Seagram-style Dark Bronze Tower (Center-Right)
    add_building_box("Skyscraper_Seagram_Dark", col_sky_mid, cam_proj, corners, proj_mat,
                     0.553, 0.626, 0.385, 0.756, y_front=275.0, depth=65.0, snap_bottom_to_ground=True)

    # Seafoam Green Glass Tower (Right)
    add_building_box("Skyscraper_GreenGlass_Right", col_sky_mid, cam_proj, corners, proj_mat,
                     0.748, 0.796, 0.340, 0.778, y_front=265.0, depth=56.0, snap_bottom_to_ground=True)

    # Dark Glass Mid-Rise (Left of Green Glass)
    add_building_box("Skyscraper_DarkGlass_MidRight", col_sky_mid, cam_proj, corners, proj_mat,
                     0.652, 0.715, 0.340, 0.488, y_front=290.0, depth=45.0, snap_bottom_to_ground=True)

    # Light Grid Mid-Rise (Right of Green Glass)
    add_building_box("Skyscraper_MidRight_Light", col_sky_mid, cam_proj, corners, proj_mat,
                     0.805, 0.892, 0.350, 0.585, y_front=295.0, depth=55.0, snap_bottom_to_ground=True)

    # Left Modern Glass Tower
    add_building_box("Skyscraper_Left_ModernGlass", col_sky_mid, cam_proj, corners, proj_mat,
                     0.198, 0.253, 0.365, 0.608, y_front=290.0, depth=22.0, snap_bottom_to_ground=True)

    # Left Gothic Spire Tower
    add_building_box("Skyscraper_Left_Gothic_Shaft", col_sky_mid, cam_proj, corners, proj_mat,
                     0.274, 0.332, 0.365, 0.640, y_front=330.0, depth=24.0, snap_bottom_to_ground=True)
    add_building_box("Skyscraper_Left_Gothic_Upper", col_sky_mid, cam_proj, corners, proj_mat,
                     0.283, 0.323, 0.640, 0.705, y_front=332.0, depth=20.0)
    add_spire_pyramid("Skyscraper_Left_Gothic_Spire", col_sky_mid, cam_proj, corners, proj_mat,
                      0.288, 0.318, 0.705, 0.305, 0.798, y_front=334.0, depth=16.0)

    # 6. Far Background Skyscrapers (Y = 380m .. 620m)
    # Empire State Building
    add_building_box("Skyscraper_EmpireState_Shaft", col_sky_far, cam_proj, corners, proj_mat,
                     0.345, 0.386, 0.410, 0.705, y_front=470.0, depth=24.0, snap_bottom_to_ground=True)
    add_building_box("Skyscraper_EmpireState_Crown", col_sky_far, cam_proj, corners, proj_mat,
                     0.352, 0.379, 0.705, 0.735, y_front=472.0, depth=20.0)
    add_spire_pyramid("Skyscraper_EmpireState_Spire", col_sky_far, cam_proj, corners, proj_mat,
                      0.358, 0.373, 0.735, 0.365, 0.835, y_front=474.0, depth=14.0)

    # Chrysler Building
    add_building_box("Skyscraper_Chrysler_Shaft", col_sky_far, cam_proj, corners, proj_mat,
                     0.638, 0.672, 0.455, 0.625, y_front=450.0, depth=22.0, snap_bottom_to_ground=True)
    add_spire_pyramid("Skyscraper_Chrysler_Spire", col_sky_far, cam_proj, corners, proj_mat,
                      0.642, 0.668, 0.625, 0.654, 0.742, y_front=452.0, depth=16.0)

    # Far Right Stepped Art Deco Tower
    add_building_box("Skyscraper_FarRight_ArtDeco_Shaft", col_sky_far, cam_proj, corners, proj_mat,
                     0.870, 0.942, 0.400, 0.655, y_front=380.0, depth=24.0, snap_bottom_to_ground=True)
    add_building_box("Skyscraper_FarRight_ArtDeco_Crown", col_sky_far, cam_proj, corners, proj_mat,
                     0.880, 0.930, 0.655, 0.720, y_front=382.0, depth=20.0)

    # Far Left Dark Tower & Beige Tower
    add_building_box("Skyscraper_FarLeft_Dark", col_sky_far, cam_proj, corners, proj_mat,
                     0.072, 0.118, 0.415, 0.648, y_front=420.0, depth=18.0, snap_bottom_to_ground=True)
    add_building_box("Skyscraper_FarLeft_Beige", col_sky_far, cam_proj, corners, proj_mat,
                     0.140, 0.186, 0.415, 0.595, y_front=460.0, depth=18.0, snap_bottom_to_ground=True)
    add_building_box("Skyscraper_FarLeft_Edge", col_sky_far, cam_proj, corners, proj_mat,
                     0.008, 0.055, 0.440, 0.548, y_front=520.0, depth=18.0, snap_bottom_to_ground=True)

    # Distant Avenue & Infill Skyscrapers
    add_building_box("Skyscraper_DistantAvenue_Left", col_sky_far, cam_proj, corners, proj_mat,
                     0.468, 0.502, 0.415, 0.612, y_front=480.0, depth=80.0, snap_bottom_to_ground=True)
    add_building_box("Skyscraper_DistantAvenue_Center", col_sky_far, cam_proj, corners, proj_mat,
                     0.495, 0.548, 0.435, 0.560, y_front=580.0, depth=100.0, snap_bottom_to_ground=True)
    add_building_box("Skyscraper_Distant_RightMid", col_sky_far, cam_proj, corners, proj_mat,
                     0.675, 0.714, 0.455, 0.592, y_front=490.0, depth=60.0, snap_bottom_to_ground=True)

    # Distant horizon catch-all strip so no gaps appear near the misty horizon
    add_building_box("Skyline_Distant_HorizonFill", col_sky_far, cam_proj, corners, proj_mat,
                     0.000, 1.000, 0.350, 0.525, y_front=720.0, depth=40.0, snap_bottom_to_ground=True, subsurf=4)

    # 7. Clean Sky Backdrop
    add_sky_backdrop(col_sky, cam_proj, corners, sky_mat)

    # 8. Animated Render Camera (set as active camera for playback/rendering!)
    cam_anim = create_animated_camera(scene, col_cams)
    scene.camera = cam_anim

    # Configure viewport shading to Material Preview / Rendered feel when opened
    bpy.ops.wm.save_as_mainfile(filepath=BLEND_OUT)
    print(f"SAVED_BLEND: {BLEND_OUT}")

    # Optional verification renders
    if RENDER_DIR:
        os.makedirs(RENDER_DIR, exist_ok=True)
        scene.render.image_settings.file_format = 'PNG'

        # 1. Projection camera (should match source image 1:1)
        scene.camera = cam_proj
        scene.render.filepath = os.path.join(RENDER_DIR, "verify_cam_proj.png")
        bpy.ops.render.render(write_still=True)

        # 2. Animated camera at frame 120 (parallax dolly-in)
        scene.camera = cam_anim
        scene.frame_set(120)
        scene.render.filepath = os.path.join(RENDER_DIR, "verify_parallax_end.png")
        bpy.ops.render.render(write_still=True)

        # 3. 3/4 Elevated Overview Camera to inspect 3D geometry
        ov_data = bpy.data.cameras.new("Cam_Overview_Temp")
        ov_data.lens = 28.0
        ov_data.clip_end = 5000.0
        ov_obj = bpy.data.objects.new("Cam_Overview_Temp", ov_data)
        col_cams.objects.link(ov_obj)
        ov_obj.location = Vector((-160.0, -40.0, 180.0))
        direction = Vector((10.0, 260.0, 40.0)) - ov_obj.location
        ov_obj.rotation_euler = direction.to_track_quat('-Z', 'Y').to_euler()
        scene.camera = ov_obj
        scene.render.filepath = os.path.join(RENDER_DIR, "verify_overview_3d.png")
        bpy.ops.render.render(write_still=True)

        # Restore active camera & remove temp overview camera
        bpy.data.objects.remove(ov_obj, do_unlink=True)
        bpy.data.cameras.remove(ov_data, do_unlink=True)
        scene.camera = cam_anim
        scene.frame_set(1)
        print("VERIFICATION_RENDERS_DONE")


if __name__ == "__main__":
    build()
