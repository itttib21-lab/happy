// Standalone demo page: the same app, camera and 3D mirror the mod runs inside the game,
// with the mod's built-in levels as the data source.
import { RideEngine } from './hw/engine.js';
import { App } from './app.js';
import { levels } from './hw/levels.js';

const params = new URLSearchParams(location.search);
const levelId = params.get('level') || 'happy-green-hills-3d';

const engine = new RideEngine({ levelId });
const app = new App({ engine, mode: 'demo' });

// the boot screen stays until the app can actually draw
function clearBoot() {
  const el = document.getElementById('fpm-boot');
  if (el) el.remove();
}

// level picker on the start card
const levelButtons = levels().map((l) => ({
  label: l.name.replace(' — 3D', ''),
  style: l.id === levelId ? undefined : 'ghost',
  onClick: () => {
    if (l.id === levelId) { app.start(); return; }
    location.search = `?level=${l.id}`;
  },
}));
const levelTitles = levels().map((l) => l.name);

app.overlay.showCard({
  kicker: `МОД · FIRST PERSON 3D · ${levelTitles.find((n, i) => levels()[i].id === levelId) || ''}`.trim(),
  title: 'HAPPY WHEELS <em>ОТ ПЕРВОГО ЛИЦА</em>',
  sub: 'Камера сидит в голове райдера. Уровень — это настоящие Box2D-фикстуры, выдавленные в 3D, '
    + 'а вид качается вместе с шеей, руками и колёсами. Это демо того же кода, который работает в игре.',
  points: [
    'выбери уровень — трасса строится из физических тел',
    'газ, тормоз, наклон и прыжок как в Happy Wheels',
    '<b>F2</b> — настройки, <b>V</b> — классический вид, <b>R</b> — заново',
  ],
  actions: [
    { label: 'ПОЕХАЛИ', onClick: () => { app.start(); } },
    ...levelButtons,
  ],
  note: 'Демо-физика — упрощённая модель Box2D. В самой игре физика остаётся игровой, мод только рисует 3D.',
});

clearBoot();
app.view.render(1 / 60);

// expose for console experiments / automated checks
window.__FPM__ = { app, engine, levels: levels().map((l) => l.id) };
