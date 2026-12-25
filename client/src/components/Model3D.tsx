import { useEffect, useRef, useState } from 'react';
import { api } from '../api';
import { switchLamp, useLamp } from '../state/lamp';
import type { Viewer } from '../three/viewer';

// The 3D views inside pages. three.js loads through import() the first time one shows. The picture underneath
// shows while the model loads and stays when it cannot, so nothing on a page depends on 3D.

const ARROWS: Record<string, [across: number, up: number]> = {
  ArrowLeft: [-0.3, 0],
  ArrowRight: [0.3, 0],
  ArrowUp: [0, 0.15],
  ArrowDown: [0, -0.15],
};

interface ModelProps {
  /** The .glb. */
  path: string;
  /** The picture to show until the model is ready. */
  picture: string;
  colour: string;
  /** The product's name, for the picture's description. */
  name: string;
  /** Called when the model cannot be shown, so the page can show pictures instead. */
  onFail?: () => void;
}

/** A model to turn, on a product page and in the product editor. A new path starts a new view. */
export const Model3D = (props: ModelProps) => <ModelView key={props.path} {...props} />;

function ModelView({ path, picture, colour, name, onFail }: ModelProps) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const viewer = useRef<Viewer | null>(null);
  const shownColour = useRef(colour);
  const failed = useRef(onFail);
  const [state, setState] = useState<'loading' | 'ready' | 'failed'>('loading');
  const [isLamp, setIsLamp] = useState(false);
  const lampOn = useLamp();

  useEffect(() => {
    failed.current = onFail;
  });

  useEffect(() => {
    const stop = new AbortController();
    import('../three/viewer')
      .then(({ createViewer }) => createViewer(canvas.current!, api.fileUrl(path), shownColour.current, stop.signal))
      .then((made) => {
        if (stop.signal.aborted) return made.dispose();
        made.paint(shownColour.current);
        viewer.current = made;
        setIsLamp(made.isLamp);
        setState('ready');
      })
      .catch(() => {
        if (stop.signal.aborted) return;
        setState('failed');
        failed.current?.();
      });
    return () => {
      stop.abort();
      viewer.current?.dispose();
      viewer.current = null;
    };
  }, [path]);

  useEffect(() => {
    shownColour.current = colour;
    viewer.current?.paint(colour);
  }, [colour]);

  return (
    <div className={`model ${state}`}>
      <img src={api.fileUrl(picture)} alt={state === 'ready' ? '' : `${name} in ${colour}`} width={800} height={800} />
      {state !== 'failed' && (
        <canvas
          ref={canvas}
          tabIndex={0}
          role="img"
          aria-label={`${name} in ${colour}, in 3D. Use the arrow keys to turn it.`}
          onKeyDown={(event) => {
            const move = ARROWS[event.key];
            if (!move) return;
            event.preventDefault();
            viewer.current?.turn(...move);
          }}
        />
      )}
      {state === 'ready' && (
        <div className="model-tools">
          {isLamp && (
            <button type="button" className="lamp-button" onClick={switchLamp}>
              {lampOn ? 'Turn off' : 'Turn on'}
            </button>
          )}
          <span>Drag to turn</span>
          <button type="button" aria-label="Zoom out" onClick={() => viewer.current?.zoom(-0.8)}>
            −
          </button>
          <button type="button" aria-label="Zoom in" onClick={() => viewer.current?.zoom(0.8)}>
            +
          </button>
        </div>
      )}
      {state === 'loading' && (
        <div className="model-tools">
          <span role="status">Loading 3D</span>
        </div>
      )}
    </div>
  );
}

/** A product card's model, drawn by the renderer all cards share. The card's picture stays underneath. */
export function CardModel({ path, colour }: { path: string; colour: string }) {
  const canvas = useRef<HTMLCanvasElement>(null);
  useEffect(() => {
    let cancelled = false;
    let remove: (() => void) | undefined;
    import('../three/cards')
      .then(({ addCard }) => {
        if (!cancelled) remove = addCard(canvas.current!, api.fileUrl(path), colour);
      })
      // No WebGL: the picture stays.
      .catch(() => {});
    return () => {
      cancelled = true;
      remove?.();
    };
  }, [path, colour]);
  return <canvas ref={canvas} aria-hidden="true" />;
}
