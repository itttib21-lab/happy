# Что мод использует из игры

Мод работает поверх стабильного API лоадера — `window.HWMod` — и не копирует
внутренние id вебпака.

| API | Где используется | Зачем |
| --- | --- | --- |
| `HWMod.on('session' / 'menu' / 'restart' / 'death' / 'finish' / 'character' / 'tick')` | `src/hw/main.js` | жизненный цикл вида |
| `HWMod.session()`, `HWMod.character()`, `HWMod.world()` | `src/hw/main.js`, `src/hw/live.js` | доступ к миру и райдеру |
| `HWMod.pixi()` | `src/hw/main.js` | опционально спрятать 2D-спрайты (`Прятать 2D-райдера`) |
| `HWMod.log()` | `src/hw/main.js` | сообщение о готовности |
| `HWMod.version`, `HWMod.game` | меню мода | показать версию SDK/игры |

Больше ничего не требуется. Если в твоей сборке API называется иначе, поправь
`src/hw/main.js` — вся остальная логика (3D, камера, маппинг) от API не зависит.

## Что читается из Box2D-объектов

`src/hw/body-source.js` пробует по очереди несколько имён, чтобы работать и с
нативным Box2D-портом, и с разными обёртками:

```js
body.GetPosition() / body.GetWorldCenter() / body.m_xf.p
body.GetAngle()    / body.angle / body.m_xf.q (кватернион 2D садится в cos/sin)
body.GetType()     / body.isStatic / body.GetMass()
body.GetFixtureList() / body.m_fixtureList / body.fixtures[]
fixture.GetShape() / fixture.m_shape
shape.GetVertices() / shape.m_vertices / shape.GetVertexCount()
shape.m_radius / shape.radius
shape.GetType() === 1 → круг, 2 → полигон (b2Shape::Type)
```

Если чего-то нет — фикстура пропускается, а не ломает кадр. Всё обёрнуто в `safe()`.

## Совместимость

* JHWML / HWML для Steam Happy Wheels 1.99.x — целевая платформа.
* Веб-демо на totaljerkface.com: мод туда не ставится (лоадер подменяет файл игры).
  Демо в этом репозитории повторяет код мода, чтобы можно было посмотреть механику.
