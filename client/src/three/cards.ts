import { Mesh, PerspectiveCamera, PlaneGeometry, ShadowMaterial } from 'three';
import { lampIsOn, onLampSwitch } from '../state/lamp';
import { damp, loadModel, makeStage, reducedMotion, type Model, type Stage } from './models';

// The models on product cards. Browsers allow only a few WebGL contexts, so every card shares one hidden renderer:
// it draws each card in turn and copies the picture onto the card's own canvas. A card turns a little as the page
// scrolls past it and follows the mouse across it; with reduced motion only the mouse turns it.

interface Card {
  canvas: HTMLCanvasElement;
  url: string;
  model: Model | null;
  visible: boolean;
  turn: number;
  wanted: number;
  /** The angle last drawn, so a card that has not moved is not drawn again. */
  drawnAt: number | null;
}

const cards = new Set<Card>();
let stage: (Stage & { camera: PerspectiveCamera }) | null = null;
/** A copy of each model the shared renderer has drawn, by address, to free with it. */
const drawn = new Map<string, Model>();
let frame = 0;
let last = 0;
let freeLater = 0;
let stopListening = () => {};
/** Set when the browser could not make a renderer, so later cards do not try again. */
let noWebGL = false;

function makeSharedStage() {
  const shared = makeStage(undefined, true);
  const camera = new PerspectiveCamera(28, 1, 0.1, 50);
  shared.sun.position.set(-2.5, 5, 3);
  shared.sun.shadow.mapSize.set(1024, 1024);
  Object.assign(shared.sun.shadow.camera, { left: -2.2, right: 2.2, top: 2.2, bottom: -2.2 });
  const ground = new Mesh(new PlaneGeometry(20, 20), new ShadowMaterial({ opacity: 0.2 }));
  ground.rotation.x = -Math.PI / 2;
  ground.receiveShadow = true;
  shared.scene.add(ground);
  return { ...shared, camera };
}

function draw(now: number) {
  frame = 0;
  if (!stage) return;
  const seconds = Math.min(0.05, (now - last) / 1000);
  last = now;
  const reduced = reducedMotion();
  const { renderer, scene, camera } = stage;
  for (const card of cards) {
    if (!card.visible || !card.model) continue;
    const box = card.canvas.getBoundingClientRect();
    const pixels = Math.round(box.width * Math.min(devicePixelRatio, 1.75));
    if (!pixels) continue;
    card.turn = damp(card.turn, card.wanted, seconds, 8);
    if (Math.abs(card.turn - card.wanted) > 0.002) ask();
    const scrolled = reduced ? 0 : ((box.top + box.height / 2) / innerHeight - 0.5) * 1.5;
    const angle = -0.45 + scrolled + card.turn;
    if (card.drawnAt !== null && Math.abs(angle - card.drawnAt) < 0.004 && card.canvas.width === pixels) continue;
    card.drawnAt = angle;
    const { root, height } = card.model;
    renderer.setSize(pixels, pixels, false);
    root.rotation.y = angle;
    camera.position.set(0, height / 2 + 1.1, 5.3);
    camera.lookAt(0, height / 2, 0);
    card.model.light(Number(lampIsOn()));
    scene.add(root);
    renderer.render(scene, camera);
    scene.remove(root);
    drawn.set(card.url, card.model);
    card.canvas.width = card.canvas.height = pixels;
    card.canvas.getContext('2d')?.drawImage(renderer.domElement, 0, 0);
    card.canvas.classList.add('ready');
  }
}

function ask() {
  frame ||= requestAnimationFrame(draw);
}

function redrawLamps() {
  for (const card of cards) if (card.model?.isLamp) card.drawnAt = null;
  ask();
}

/** Frees the shared renderer once no card has needed it for a while, as when staff open the admin. */
function freeStage() {
  if (cards.size || !stage) return;
  cancelAnimationFrame(frame);
  frame = 0;
  for (const model of drawn.values()) model.free();
  drawn.clear();
  stage.free();
  stage = null;
}

/**
 * Shows a model on a card's canvas, loading it when the card comes near the screen. Returns how to take it off.
 * Throws when the browser has no WebGL; the card then keeps its picture.
 */
export function addCard(canvas: HTMLCanvasElement, url: string, colour: string) {
  if (noWebGL) throw new Error('This browser cannot show 3D.');
  clearTimeout(freeLater);
  try {
    stage ??= makeSharedStage();
  } catch (error) {
    noWebGL = true;
    throw error;
  }
  const card: Card = { canvas, url, model: null, visible: false, turn: 0, wanted: 0, drawnAt: null };
  if (!cards.size) {
    addEventListener('scroll', ask, { passive: true });
    addEventListener('resize', ask);
    stopListening = onLampSwitch(redrawLamps);
  }
  cards.add(card);

  let loading = false;
  const near = new IntersectionObserver(
    ([entry]) => {
      card.visible = entry.isIntersecting;
      ask();
      if (!card.visible || loading) return;
      loading = true;
      loadModel(url).then(
        (model) => {
          model.paint(colour);
          card.model = model;
          ask();
        },
        // The picture stays.
        () => {},
      );
    },
    { rootMargin: '80px' },
  );
  near.observe(canvas);

  const area = canvas.closest('.card') ?? canvas;
  const follow = (event: Event) => {
    const pointer = event as PointerEvent;
    if (pointer.pointerType !== 'mouse') return;
    const box = area.getBoundingClientRect();
    card.wanted = ((pointer.clientX - box.left) / box.width - 0.5) * 3.2;
    ask();
  };
  const settle = () => {
    card.wanted = 0;
    ask();
  };
  area.addEventListener('pointermove', follow);
  area.addEventListener('pointerleave', settle);

  return () => {
    cards.delete(card);
    near.disconnect();
    area.removeEventListener('pointermove', follow);
    area.removeEventListener('pointerleave', settle);
    if (cards.size) return;
    removeEventListener('scroll', ask);
    removeEventListener('resize', ask);
    stopListening();
    freeLater = window.setTimeout(freeStage, 5000);
  };
}
