// The 3D view of a STEP model on this computer. The page that loads this script carries the model itself
// (window.ROUTEFAB_MODEL = { name, step: base64 }); the STEP reader and its WebAssembly code are local files too, so
// nothing is requested from the network and the model leaves the computer nowhere.
import * as THREE from 'three';
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js';

const bytesOf = (b64) => { const bin = atob(b64); const out = new Uint8Array(bin.length); for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i); return out; };
const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };
const fmt = (n) => (Math.round(n * 10) / 10).toString();

async function start() {
  const model = window.ROUTEFAB_MODEL ?? {};
  document.title = `${model.name ?? 'Model'} - 3D view`;
  const bar = el('header', 'bar');
  const name = el('strong', 'name', model.name ?? '');
  const facts = el('span', 'facts', 'Reading the model…');
  const buttons = el('span', 'buttons');
  bar.append(name, facts, buttons);
  const stage = el('main', 'stage');
  document.body.append(bar, stage);
  const fail = (text) => { facts.textContent = text; facts.classList.add('bad'); window.ROUTEFAB_VIEW = { ok: false, error: text }; };

  let result;
  try {
    const occt = await window.occtimportjs({ wasmBinary: bytesOf(window.ROUTEFAB_OCCT_WASM) });
    result = occt.ReadStepFile(bytesOf(model.step ?? ''), null);
  } catch (e) {
    return fail(`The model could not be read: ${e?.message ?? e}`);
  }
  if (!result?.success || !result.meshes?.length) return fail('The file has no solid bodies this viewer can show.');

  const dark = window.matchMedia('(prefers-color-scheme: dark)').matches;
  const renderer = new THREE.WebGLRenderer({ antialias: true, preserveDrawingBuffer: true });
  renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
  stage.append(renderer.domElement);
  const scene = new THREE.Scene();
  scene.background = new THREE.Color(dark ? 0x14181d : 0xf3f4f6);
  scene.add(new THREE.HemisphereLight(0xffffff, dark ? 0x202830 : 0x8a8f98, 1.15));
  const sun = new THREE.DirectionalLight(0xffffff, 1.6);
  scene.add(sun);
  const group = new THREE.Group();
  scene.add(group);

  let triangles = 0;
  for (const m of result.meshes) {
    const g = new THREE.BufferGeometry();
    g.setAttribute('position', new THREE.Float32BufferAttribute(m.attributes.position.array, 3));
    if (m.attributes.normal) g.setAttribute('normal', new THREE.Float32BufferAttribute(m.attributes.normal.array, 3));
    g.setIndex(new THREE.BufferAttribute(Uint32Array.from(m.index.array), 1));
    if (!m.attributes.normal) g.computeVertexNormals();
    triangles += m.index.array.length / 3;
    const color = m.color ? new THREE.Color(m.color[0], m.color[1], m.color[2]) : new THREE.Color(0x8fa3b8);
    const mesh = new THREE.Mesh(g, new THREE.MeshStandardMaterial({ color, metalness: 0.15, roughness: 0.62, side: THREE.DoubleSide, polygonOffset: true, polygonOffsetFactor: 1, polygonOffsetUnits: 1 }));
    mesh.name = m.name ?? '';
    group.add(mesh);
    group.add(new THREE.LineSegments(new THREE.EdgesGeometry(g, 28), new THREE.LineBasicMaterial({ color: dark ? 0x0b0e12 : 0x2b3340, transparent: true, opacity: 0.55 })));
  }
  // STEP models stand with Z up; the view is turned so that Z is up on the screen too
  group.rotation.x = -Math.PI / 2;
  group.updateMatrixWorld(true);
  const box = new THREE.Box3().setFromObject(group);
  const size = box.getSize(new THREE.Vector3());
  const centre = box.getCenter(new THREE.Vector3());
  const radius = Math.max(size.length() / 2, 1e-3);

  const camera = new THREE.PerspectiveCamera(32, 1, radius / 100, radius * 100);
  const controls = new OrbitControls(camera, renderer.domElement);
  controls.target.copy(centre);
  const look = (dir) => {
    const d = new THREE.Vector3(...dir).normalize();
    camera.position.copy(centre).addScaledVector(d, radius / Math.sin((camera.fov * Math.PI) / 360) * 1.08);
    camera.up.set(0, 1, 0);
    if (Math.abs(d.y) > 0.99) camera.up.set(0, 0, -1);
    controls.update();
  };
  const views = { Isometric: [1, 0.8, 1], Front: [0, 0, 1], Top: [0, 1, 0], Right: [1, 0, 0] };
  for (const [text, dir] of Object.entries(views)) {
    const b = el('button', '', text);
    b.type = 'button';
    b.addEventListener('click', () => look(dir));
    buttons.append(b);
  }
  const resize = () => {
    const w = stage.clientWidth, h = stage.clientHeight;
    renderer.setSize(w, h, false);
    camera.aspect = w / Math.max(h, 1);
    camera.updateProjectionMatrix();
  };
  window.addEventListener('resize', resize);
  resize();
  look(views.Isometric);
  const draw = () => {
    sun.position.copy(camera.position).add(new THREE.Vector3(radius, radius * 2, radius));
    controls.update();
    renderer.render(scene, camera);
    requestAnimationFrame(draw);
  };
  draw();

  // the size as the model stands: X, Y, Z of the STEP file (the view above only turns the picture)
  const sx = size.x, sy = size.z, sz = size.y;
  facts.textContent = `${result.meshes.length} ${result.meshes.length === 1 ? 'body' : 'bodies'} · ${fmt(sx)} x ${fmt(sy)} x ${fmt(sz)} mm · drag to turn, wheel to zoom, right button to move`;
  window.ROUTEFAB_VIEW = { ok: true, bodies: result.meshes.length, triangles, size: [sx, sy, sz] };
}

start();
