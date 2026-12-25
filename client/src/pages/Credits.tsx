import { useTitle } from '../state/shop';

// The same list is in CREDITS.md.

const SAMPLES = 'https://github.com/KhronosGroup/glTF-Sample-Assets/tree/main/Models';

const MODELS: [product: string, model: string, by: string][] = [
  ['Curve velvet sofa', 'GlamVelvetSofa', 'Eric Chadwick'],
  ['Silk floor pouf', 'SpecularSilkPouf', 'Eric Chadwick'],
  ['Glass globe lamp', 'IridescenceLamp', 'Eric Chadwick'],
  ['Copper barn light', 'AnisotropyBarnLamp', 'Eric Chadwick'],
  ['Summit chronograph', 'ChronographWatch', 'Eric Chadwick'],
  ['Aviator sunglasses', 'SunglassesKhronos', 'Eric Chadwick'],
  ['Caladium in clay pot', 'DiffuseTransmissionPlant', 'Eric Chadwick and Rico Cilliers'],
  ['Glide runner', 'MaterialsVariantsShoe', 'Shopify'],
];

export function Credits() {
  useTitle('Picture and 3D credits');
  return (
    <>
      <h1>Picture and 3D credits</h1>
      <p>
        The sample products, in 3D and in pictures, come from the <a href={SAMPLES}>Khronos glTF sample collection</a>.
        These models are used under <a href="https://creativecommons.org/licenses/by/4.0/">CC BY 4.0</a>. The other
        models are in the public domain. We made the files smaller, simplified some shapes, glass and lighting, renamed
        the colours, and made the two lamps light up.
      </p>
      <ul className="facts">
        {MODELS.map(([product, model, by]) => (
          <li key={model}>
            {product}: <a href={`${SAMPLES}/${model}`}>{model}</a> by {by}
          </li>
        ))}
      </ul>
    </>
  );
}
