import {
  Box3,
  DirectionalLight,
  Group,
  NeutralToneMapping,
  PCFShadowMap,
  PMREMGenerator,
  PointLight,
  Scene,
  TextureLoader,
  Vector3,
  WebGLRenderer,
  type Material,
  type Mesh,
  type MeshStandardMaterial,
  type Object3D,
  type Texture,
} from 'three';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import { GLTFLoader, type GLTF } from 'three/addons/loaders/GLTFLoader.js';

// What the three 3D views share: each model loads once, and every view draws on the same kind of stage.
// Only the 3D views import this, and pages reach them through import(), so three.js loads when a view needs it.

/** A glTF material. Glass from KHR_materials_transmission arrives on MeshPhysicalMaterial. */
type Surface = MeshStandardMaterial & { transmission?: number };

interface Prepared {
  scene: Group;
  /** For each mesh, in the order meshesOf finds them: the material it wears in each colour variant. */
  looks: Record<string, Surface>[];
  /** The materials that shine when the lamp is on, with how strongly the model asked them to. */
  glows: { material: Surface; strength: number }[];
}

export interface Model {
  /** Stands on the ground at the middle, two units across at its widest. */
  root: Group;
  height: number;
  /** True when a material's name starts with Glow. */
  isLamp: boolean;
  /** Puts on a colour variant, named exactly like the product's colour. Unknown names change nothing. */
  paint(colour: string): void;
  /** From 0, off, to 1, on. */
  light(level: number): void;
  /**
   * Releases what the model's file uploaded, in every colour, for all its copies at once. They stay usable, and
   * upload again when next drawn.
   */
  free(): void;
}

export interface Stage {
  renderer: WebGLRenderer;
  scene: Scene;
  sun: DirectionalLight;
  /** Frees the stage's own boxes and ground, its lighting and the renderer. Models free themselves. */
  free(): void;
}

export const meshesOf = (object: Object3D) => {
  const meshes: Mesh[] = [];
  object.traverse((each) => {
    if ((each as Mesh).isMesh) meshes.push(each as Mesh);
  });
  return meshes;
};

const isGlow = (material: Material) => material.name.startsWith('Glow');

export const reducedMotion = () => matchMedia('(prefers-reduced-motion: reduce)').matches;

export const clamp = (value: number, low: number, high: number) => Math.min(high, Math.max(low, value));

/** Moves from towards to, the same distance each second however often frames come. */
export const damp = (from: number, to: number, seconds: number, rate = 7) =>
  from + (to - from) * (1 - Math.exp(-rate * seconds));

/**
 * Real transmission needs a second render of everything behind the glass. Plain transparency looks close enough
 * at this size: dark glass stays nearly solid and clear glass lets most light through.
 */
function seeThrough(material: Surface) {
  if (!material.transmission) return;
  const dark = material.color.r + material.color.g + material.color.b < 0.6;
  material.transmission = 0;
  material.transparent = true;
  material.opacity = dark ? 0.93 : 0.28;
  material.depthWrite = false;
}

/** Collects the colour variants and the glowing parts once, when a model first loads. */
async function prepare({ scene, parser }: GLTF): Promise<Prepared> {
  const variants: { name: string }[] = parser.json.extensions?.KHR_materials_variants?.variants ?? [];
  const names = variants.map((variant) => variant.name);
  const looks: Record<string, Surface>[] = [];
  for (const mesh of meshesOf(scene)) {
    const look: Record<string, Surface> = {};
    const own = mesh.material as Surface;
    const mappings: { material: number; variants: number[] }[] =
      mesh.userData.gltfExtensions?.KHR_materials_variants?.mappings ?? [];
    for (const mapping of mappings) {
      mesh.material = await parser.getDependency('material', mapping.material);
      parser.assignFinalMaterial(mesh);
      seeThrough(mesh.material as Surface);
      for (const variant of mapping.variants) look[names[variant]] = mesh.material as Surface;
    }
    mesh.material = own;
    seeThrough(own);
    mesh.castShadow = !own.transparent;
    mesh.receiveShadow = true;
    looks.push(look);
  }
  const shining = new Set(meshesOf(scene).map((mesh) => mesh.material as Surface).filter(isGlow));
  return { scene, looks, glows: [...shining].map((material) => ({ material, strength: material.emissiveIntensity })) };
}

const loader = new GLTFLoader().register((parser) => {
  // Pictures inside a model load as images. The content policy lets images come from blob: addresses, but not
  // fetch(), which the loader's usual ImageBitmapLoader uses.
  parser.textureLoader = new TextureLoader(parser.options.manager);
  return { name: 'image-textures' };
});

const loaded = new Map<string, Promise<Prepared>>();

/** Loads a .glb once, and gives each caller its own copy to place. A failed load is tried again next time. */
export async function loadModel(url: string): Promise<Model> {
  let loading = loaded.get(url);
  if (!loading) {
    loading = loader.loadAsync(url).then(prepare);
    loaded.set(url, loading);
    loading.catch(() => loaded.delete(url));
  }
  const prepared = await loading;
  const { scene, looks, glows } = prepared;
  const copy = scene.clone(true);
  const box = new Box3().setFromObject(copy);
  const size = box.getSize(new Vector3());
  const centre = box.getCenter(new Vector3());
  const scale = 2 / Math.max(size.x, size.y, size.z);
  copy.position.sub(new Vector3(centre.x, box.min.y, centre.z));
  const scaled = new Group();
  scaled.scale.setScalar(scale);
  scaled.add(copy);
  const root = new Group();
  root.add(scaled);
  const meshes = meshesOf(copy);
  const bulb = new PointLight(0xffcf7d, 0, 9);
  if (glows.length) {
    const shining = new Box3();
    for (const mesh of meshes) if (isGlow(mesh.material as Material)) shining.expandByObject(mesh);
    shining.getCenter(bulb.position);
    root.add(bulb);
  }
  return {
    root,
    height: size.y * scale,
    isLamp: glows.length > 0,
    paint(colour) {
      meshes.forEach((mesh, index) => {
        mesh.material = looks[index][colour] ?? mesh.material;
      });
    },
    light(level) {
      for (const { material, strength } of glows) {
        material.emissiveIntensity = strength * level;
        if (material.transparent) material.opacity = 0.28 + 0.62 * level;
      }
      bulb.intensity = 13 * level;
    },
    free: () => freeFile(prepared),
  };
}

/** Copies share the file's geometry and materials, so this frees what any copy may have uploaded. */
function freeFile({ scene, looks }: Prepared) {
  const materials = new Set<Material>();
  meshesOf(scene).forEach((mesh, index) => {
    mesh.geometry.dispose();
    materials.add(mesh.material as Material);
    for (const look of Object.values(looks[index])) materials.add(look);
  });
  for (const material of materials) freeMaterial(material);
}

function freeMaterial(material: Material) {
  for (const value of Object.values(material)) if ((value as Texture | null)?.isTexture) (value as Texture).dispose();
  material.dispose();
}

/**
 * A renderer with soft room light and one warm sun that casts shadows. Without a canvas it makes its own, for the
 * cards, which copy from it. Throws when the browser has no WebGL; the caller then keeps the picture.
 */
export function makeStage(canvas?: HTMLCanvasElement, keepDrawing = false): Stage {
  const renderer = new WebGLRenderer({ canvas, antialias: true, alpha: true, preserveDrawingBuffer: keepDrawing });
  renderer.toneMapping = NeutralToneMapping;
  renderer.shadowMap.enabled = true;
  renderer.shadowMap.type = PCFShadowMap;
  const scene = new Scene();
  const prefilter = new PMREMGenerator(renderer);
  const room = new RoomEnvironment();
  const lighting = prefilter.fromScene(room, 0.04);
  scene.environment = lighting.texture;
  scene.environmentIntensity = 0.6;
  prefilter.dispose();
  room.dispose();
  const sun = new DirectionalLight(0xfff4e6, 2.7);
  sun.castShadow = true;
  sun.shadow.mapSize.set(2048, 2048);
  sun.shadow.radius = 5;
  sun.shadow.bias = -5e-4;
  sun.shadow.normalBias = 0.03;
  scene.add(sun, sun.target);
  return {
    renderer,
    scene,
    sun,
    free() {
      for (const mesh of meshesOf(scene)) {
        mesh.geometry.dispose();
        for (const material of [mesh.material].flat()) freeMaterial(material);
      }
      lighting.dispose();
      sun.dispose();
      renderer.dispose();
      renderer.forceContextLoss();
    },
  };
}
