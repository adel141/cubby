import {
  BoxGeometry,
  Color,
  Group,
  Mesh,
  MeshStandardMaterial,
  PerspectiveCamera,
  Raycaster,
  Vector2,
  Vector3,
  type Material,
} from 'three';
import { lampIsOn, onLampSwitch } from '../state/lamp';
import { clamp, damp, loadModel, makeStage, reducedMotion, type Model } from './models';

// The home page: five rooms in a row, built of boxes in the shop's two colours, with products standing on box
// stacks. The camera walks from room to room as the page scrolls, and leans a little towards the mouse. The rooms'
// words are in pages/Home.tsx, in the same order as ROOMS.

/** Where a product stands in a room. Sizes and places are in the room's units; a room is ROOM wide. */
interface Placed {
  slug: string;
  /** The colour variant to show, named like the product's colour. */
  colour?: string;
  x: number;
  z: number;
  /** How wide the model is drawn. */
  size: number;
  /** In radians. */
  turn: number;
  /** Width, height and depth of each box in the stack it stands on, from the floor up. */
  boxes: [number, number, number][];
  /** Hangs on the wall at this height instead, and does not turn. */
  wall?: number;
}

const ROOM = 13;

const ROOMS: Placed[][] = [
  [
    {
      slug: 'curve-sofa',
      colour: 'Champagne',
      x: 0,
      z: 0,
      size: 3.5,
      turn: -0.35,
      boxes: [
        [4.6, 0.3, 2.6],
        [4, 0.22, 2.1],
      ],
    },
    {
      slug: 'potted-plant',
      x: -2.5,
      z: -1.3,
      size: 1.7,
      turn: 0.4,
      boxes: [
        [1.5, 0.95, 1.5],
        [1.15, 0.5, 1.15],
      ],
    },
    {
      slug: 'glass-lamp',
      x: 2.35,
      z: -1.35,
      size: 1.15,
      turn: 0,
      boxes: [
        [1.5, 1.2, 1.5],
        [1.1, 0.6, 1.1],
      ],
    },
    { slug: 'silk-pouf', x: 1.75, z: 1.75, size: 1.05, turn: 0, boxes: [[1.5, 0.28, 1.5]] },
  ],
  [
    {
      slug: 'lounge-chair',
      colour: 'Peacock',
      x: -0.2,
      z: 0,
      size: 2.3,
      turn: -0.5,
      boxes: [
        [3.3, 0.5, 3],
        [2.7, 0.35, 2.4],
      ],
    },
    { slug: 'silk-pouf', x: 1.95, z: 1.1, size: 1.2, turn: 0, boxes: [[1.6, 0.5, 1.6]] },
  ],
  [
    { slug: 'barn-light', x: -1, z: -1.55, size: 1.75, turn: -0.4, boxes: [], wall: 1.75 },
    {
      slug: 'glass-lamp',
      x: 1.4,
      z: 0,
      size: 2,
      turn: 0,
      boxes: [
        [2.2, 0.7, 2.2],
        [1.7, 0.35, 1.7],
      ],
    },
  ],
  [
    {
      slug: 'garden-teacup',
      x: -0.55,
      z: 0.7,
      size: 1.9,
      turn: -0.4,
      boxes: [
        [2.8, 0.45, 2.5],
        [2.3, 0.35, 2],
      ],
    },
    {
      slug: 'orbit-speaker',
      x: 1.75,
      z: -0.4,
      size: 1.4,
      turn: -0.5,
      boxes: [
        [1.9, 1.1, 1.9],
        [1.5, 0.4, 1.5],
      ],
    },
    { slug: 'potted-plant', x: -1.6, z: -1.3, size: 1.9, turn: 1.2, boxes: [[1.6, 1.3, 1.6]] },
  ],
  [
    {
      slug: 'summit-watch',
      colour: 'Gold',
      x: -0.75,
      z: 0.3,
      size: 1.75,
      turn: -0.4,
      boxes: [
        [2.2, 0.6, 2.2],
        [1.8, 0.35, 1.8],
      ],
    },
    {
      slug: 'glide-runner',
      colour: 'Midnight',
      x: 1.25,
      z: 0.9,
      size: 1.7,
      turn: -0.6,
      boxes: [
        [2.3, 0.45, 1.9],
        [1.9, 0.2, 1.5],
      ],
    },
    { slug: 'trail-bottle', x: 1.1, z: -1.2, size: 1.45, turn: -0.4, boxes: [[1.4, 1.35, 1.4]] },
  ],
];

/** How many rooms there are, and so how far walkTo goes. */
export const STOPS = ROOMS.length;

const SUN = { on: new Color('#fff4e4'), off: new Color('#eef0ff') };

/** The six colours at the top of styles.css, so the rooms change with them. */
function shopColours() {
  const style = getComputedStyle(document.documentElement);
  const read = (name: string) => new Color(style.getPropertyValue(name).trim());
  return {
    wall: { on: read('--ground-on'), off: read('--ground-off') },
    deep: { on: read('--deep-on'), off: read('--deep-off') },
    bright: { on: read('--bright-on'), off: read('--bright-off') },
  };
}

export interface LandingEvents {
  modelUrl(slug: string): string;
  /** From 0 to 1 while the first room loads. */
  onProgress(part: number): void;
  /** The first room is drawn. The others follow. */
  onReady(): void;
  /** The first room could not load; the picture stays. */
  onFail(): void;
  /** The mouse is over a product, or over nothing, at this point on the screen. */
  onHover(slug: string | null, isLamp: boolean, x: number, y: number): void;
  /** Someone clicked a product. */
  onPick(slug: string, isLamp: boolean): void;
}

export interface Landing {
  /** Walks to a place from 0, the first room, to STOPS - 1. Between whole numbers is between rooms. */
  walkTo(place: number): void;
  dispose(): void;
}

interface Standing {
  slug: string;
  room: number;
  turn: number;
  fixed: boolean;
  root: Group;
  model: Model;
}

/** Throws when the browser has no WebGL; the page then keeps its picture. */
export function createLanding(canvas: HTMLCanvasElement, events: LandingEvents): Landing {
  const stage = makeStage(canvas);
  const { renderer, scene, sun } = stage;
  const camera = new PerspectiveCamera(30, 1, 0.1, 80);
  const colours = shopColours();
  const deep = new MeshStandardMaterial({ roughness: 0.9 });
  const bright = new MeshStandardMaterial({ roughness: 0.9 });
  const wall = new MeshStandardMaterial({ roughness: 0.9 });
  scene.background = wall.color;
  Object.assign(sun.shadow.camera, { left: -6, right: 6, top: 6, bottom: -5, near: 1, far: 30 });

  const addBox = (room: Group, material: Material, [width, height, depth]: number[], x: number, y: number, z: number) => {
    const box = new Mesh(new BoxGeometry(width, height, depth), material);
    box.position.set(x, y + height / 2, z);
    box.castShadow = box.receiveShadow = true;
    room.add(box);
  };

  const standing: Standing[] = [];
  let firstLoaded = 0;
  const build = async (index: number) => {
    // Rooms take turns: a red room with black stacks, then a white or charcoal one with red and black.
    const surface = index % 2 ? bright : wall;
    const [lower, upper] = index % 2 ? [deep, wall] : [deep, bright];
    const room = new Group();
    room.position.x = index * ROOM;
    scene.add(room);
    // The end rooms reach further out, so the view never runs off the edge.
    const extra = index === 0 || index === STOPS - 1 ? 12 : 0;
    const middle = index === 0 ? -extra / 2 : extra / 2;
    addBox(room, surface, [ROOM + extra, 1, 40], middle, -1, 16);
    addBox(room, surface, [ROOM + extra, 14, 1], middle, 0, -3.5);
    if (index === 2) addBox(room, bright, [2.6, 2.9, 0.4], -1, 1.1, -2.9);
    await Promise.all(
      ROOMS[index].map(async (place) => {
        let top = place.wall ?? 0;
        place.boxes.forEach((size, level) => {
          addBox(room, level % 2 ? upper : lower, size, place.x, top, place.z);
          top += size[1];
        });
        const model = await loadModel(events.modelUrl(place.slug));
        if (index === 0) events.onProgress(0.2 + (0.7 * ++firstLoaded) / ROOMS[0].length);
        if (place.colour) model.paint(place.colour);
        model.root.scale.setScalar(place.size / 2);
        model.root.position.set(place.x, top, place.z);
        model.root.rotation.y = place.turn;
        room.add(model.root);
        standing.push({
          slug: place.slug,
          room: index,
          turn: place.turn,
          fixed: place.wall !== undefined,
          root: model.root,
          model,
        });
      }),
    );
  };

  const still = reducedMotion();
  const mouse = { x: 0, y: 0 };
  const shown = { place: 0, x: 0, y: 0, lamp: Number(lampIsOn()) };
  let goal = 0;
  let frame = 0;
  let last = 0;
  let onScreen = true;
  let closed = false;

  const draw = (now: number) => {
    frame = 0;
    const seconds = Math.min(0.05, (now - last) / 1000);
    last = now;
    shown.place = still ? Math.round(goal) : damp(shown.place, goal, seconds, 8);
    shown.x = still ? 0 : damp(shown.x, mouse.x, seconds, 4);
    shown.y = still ? 0 : damp(shown.y, mouse.y, seconds, 4);
    const on = Number(lampIsOn());
    shown.lamp = still ? on : damp(shown.lamp, on, seconds, 6);
    deep.color.lerpColors(colours.deep.off, colours.deep.on, shown.lamp);
    bright.color.lerpColors(colours.bright.off, colours.bright.on, shown.lamp);
    wall.color.lerpColors(colours.wall.off, colours.wall.on, shown.lamp);
    sun.color.lerpColors(SUN.off, SUN.on, shown.lamp);
    sun.intensity = 1.5 + 0.5 * shown.lamp;
    scene.environmentIntensity = 0.42 + 0.08 * shown.lamp;
    for (const { model } of standing) model.light(shown.lamp);

    const { clientWidth: width, clientHeight: height } = canvas;
    // Wide screens put the words on the left, so the rooms shift right; narrow ones put them below.
    const wide = innerWidth > 960;
    const across = shown.place * ROOM;
    const between = Math.sin((shown.place % 1) * Math.PI);
    const distance = clamp((wide ? 16.2 : 10.6) / (width / height), 11.5, 24);
    camera.aspect = width / height;
    camera.setViewOffset(width, height, wide ? -width * 0.19 : 0, wide ? 0 : height * 0.14, width, height);
    camera.position.set(across + shown.x * 1.7 + 0.9, 3 - shown.y * 0.9 + between * 1.4, distance + between * 3);
    camera.lookAt(across + shown.x * 0.2, 1.25, 0);
    sun.position.set(across - 4, 9, 7);
    sun.target.position.set(across, 0, 0);
    for (const { room, turn, fixed, root } of standing)
      if (!fixed) root.rotation.y = turn + (shown.place - room) * 1.5 + shown.x * 0.35;
    renderer.render(scene, camera);

    const left =
      Math.abs(shown.lamp - on) +
      Math.abs(shown.place - (still ? shown.place : goal)) +
      (still ? 0 : Math.abs(shown.x - mouse.x) + Math.abs(shown.y - mouse.y));
    if (left > 8e-4) ask();
  };

  function ask() {
    if (!frame && onScreen && !closed) frame = requestAnimationFrame(draw);
  }

  const resized = new ResizeObserver(() => {
    renderer.setPixelRatio(Math.min(devicePixelRatio, 1.75));
    renderer.setSize(canvas.clientWidth, canvas.clientHeight, false);
    ask();
  });
  resized.observe(canvas);
  const seen = new IntersectionObserver(([entry]) => {
    onScreen = entry.isIntersecting;
    ask();
  });
  seen.observe(canvas);

  /** The product under the pointer in the room in view, nearest the middle of it first. */
  const ray = new Raycaster();
  const pointAt = (event: MouseEvent) => {
    const box = canvas.getBoundingClientRect();
    const at = new Vector2(((event.clientX - box.left) / box.width) * 2 - 1, 1 - ((event.clientY - box.top) / box.height) * 2);
    ray.setFromCamera(at, camera);
    const hits = standing
      .filter((each) => Math.abs(each.room - shown.place) < 0.6)
      .flatMap((each) => {
        const middle = each.root.getWorldPosition(new Vector3());
        const reach = each.root.scale.x * 0.85;
        middle.y += (each.root.scale.x * each.model.height) / 2;
        const off = ray.ray.distanceToPoint(middle);
        return off < reach ? [{ slug: each.slug, isLamp: each.model.isLamp, closeness: off / reach }] : [];
      });
    return hits.sort((a, b) => a.closeness - b.closeness)[0] ?? null;
  };
  const move = (event: PointerEvent) => {
    if (event.pointerType !== 'mouse') return;
    mouse.x = (event.clientX / innerWidth) * 2 - 1;
    mouse.y = (event.clientY / innerHeight) * 2 - 1;
    const hit = event.target === canvas ? pointAt(event) : null;
    canvas.style.cursor = hit ? 'pointer' : '';
    events.onHover(hit?.slug ?? null, hit?.isLamp ?? false, event.clientX, event.clientY);
    ask();
  };
  const click = (event: MouseEvent) => {
    const hit = pointAt(event);
    if (hit) events.onPick(hit.slug, hit.isLamp);
  };
  const stopListening = onLampSwitch(ask);
  addEventListener('pointermove', move, { passive: true });
  canvas.addEventListener('click', click);

  (async () => {
    try {
      await build(0);
    } catch (error) {
      if (!closed) events.onFail();
      throw error;
    }
    if (closed) return;
    ask();
    // Two frames, so the first room is on screen before the picture goes.
    requestAnimationFrame(() => requestAnimationFrame(() => closed || events.onReady()));
    for (let index = 1; index < STOPS && !closed; index++) {
      await build(index);
      ask();
    }
  })().catch((error) => console.warn('Some of the 3D rooms did not load', error));

  return {
    walkTo(place) {
      goal = clamp(place, 0, STOPS - 1);
      ask();
    },
    dispose() {
      closed = true;
      cancelAnimationFrame(frame);
      resized.disconnect();
      seen.disconnect();
      stopListening();
      removeEventListener('pointermove', move);
      canvas.removeEventListener('click', click);
      for (const { model } of standing) model.free();
      stage.free();
    },
  };
}
