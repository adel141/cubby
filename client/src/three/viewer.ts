import { Mesh, PerspectiveCamera, PlaneGeometry, ShadowMaterial } from 'three';
import { lampIsOn, onLampSwitch } from '../state/lamp';
import { clamp, damp, loadModel, makeStage, reducedMotion } from './models';

// The model on a product page. It turns slowly by itself until someone drags it, uses the arrow keys or zooms, and
// with reduced motion it never moves by itself. Frames are drawn only while something is changing and the view is
// on screen.

export interface Viewer {
  isLamp: boolean;
  paint(colour: string): void;
  /** Positive comes closer. */
  zoom(by: number): void;
  /** In radians: across turns the model, up raises the camera. */
  turn(across: number, up: number): void;
  dispose(): void;
}

/**
 * Loads the model and starts drawing on the canvas. Stops before making a renderer if the signal is aborted
 * meanwhile, since two renderers on one canvas would share, and then lose, one context. Throws when the model does
 * not load or the browser has no WebGL.
 */
export async function createViewer(
  canvas: HTMLCanvasElement,
  url: string,
  colour: string,
  signal?: AbortSignal,
): Promise<Viewer> {
  const model = await loadModel(url);
  signal?.throwIfAborted();
  const stage = makeStage(canvas);
  const { renderer, scene, sun } = stage;
  const camera = new PerspectiveCamera(28, 1, 0.1, 50);
  sun.position.set(-2.5, 5, 3);
  Object.assign(sun.shadow.camera, { left: -2.2, right: 2.2, top: 2.2, bottom: -2.2 });
  const ground = new Mesh(new PlaneGeometry(20, 20), new ShadowMaterial({ opacity: 0.22 }));
  ground.rotation.x = -Math.PI / 2;
  ground.receiveShadow = true;
  scene.add(ground, model.root);
  model.paint(colour);

  const wanted = { across: -0.45, up: 0.2, distance: 5.4 };
  const shown = { ...wanted };
  let lamp = Number(lampIsOn());
  // Still once someone has turned it themselves.
  let still = reducedMotion();
  let frame = 0;
  let last = 0;
  let onScreen = true;

  const draw = (now: number) => {
    frame = 0;
    const seconds = Math.min(0.05, (now - last) / 1000);
    last = now;
    if (!still) wanted.across += seconds * 0.35;
    let moving = !still;
    for (const key of ['across', 'up', 'distance'] as const) {
      shown[key] = damp(shown[key], wanted[key], seconds, 9);
      if (Math.abs(shown[key] - wanted[key]) > 5e-4) moving = true;
    }
    if (model.isLamp) {
      const on = Number(lampIsOn());
      lamp = reducedMotion() ? on : damp(lamp, on, seconds, 8);
      if (Math.abs(lamp - on) > 0.001) moving = true;
      model.light(lamp);
      sun.intensity = 1.9;
      scene.environmentIntensity = 0.42;
    }
    model.root.rotation.y = shown.across;
    const middle = model.height / 2;
    camera.position.set(0, middle + Math.sin(shown.up) * shown.distance, Math.cos(shown.up) * shown.distance);
    camera.lookAt(0, middle, 0);
    renderer.render(scene, camera);
    if (moving) ask();
  };

  function ask() {
    if (!frame && onScreen) frame = requestAnimationFrame(draw);
  }

  const resized = new ResizeObserver(() => {
    renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
    renderer.setSize(canvas.clientWidth, canvas.clientHeight, false);
    camera.aspect = canvas.clientWidth / Math.max(1, canvas.clientHeight);
    camera.updateProjectionMatrix();
    ask();
  });
  resized.observe(canvas);
  const seen = new IntersectionObserver(([entry]) => {
    onScreen = entry.isIntersecting;
    ask();
  });
  seen.observe(canvas);

  const turn = (across: number, up: number) => {
    still = true;
    wanted.across += across;
    wanted.up = clamp(wanted.up + up, -0.02, 1.25);
    ask();
  };
  const drag = (event: PointerEvent) => {
    if (event.buttons) turn(event.movementX * 0.011, event.movementY * 0.008);
  };
  const hold = (event: PointerEvent) => canvas.setPointerCapture(event.pointerId);
  const stopListening = onLampSwitch(ask);
  canvas.addEventListener('pointerdown', hold);
  canvas.addEventListener('pointermove', drag);

  return {
    isLamp: model.isLamp,
    paint(name) {
      model.paint(name);
      ask();
    },
    zoom(by) {
      still = true;
      wanted.distance = clamp(wanted.distance - by, 3, 6.6);
      ask();
    },
    turn,
    dispose() {
      cancelAnimationFrame(frame);
      onScreen = false;
      resized.disconnect();
      seen.disconnect();
      stopListening();
      canvas.removeEventListener('pointerdown', hold);
      canvas.removeEventListener('pointermove', drag);
      model.free();
      stage.free();
    },
  };
}
