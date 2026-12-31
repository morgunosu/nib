const $ = selector => document.querySelector(selector);
const lang = new URLSearchParams(location.search).get('lang');
const english = lang === 'en' || (lang !== 'ru' && !navigator.language.startsWith('ru'));
if (english) {
  document.documentElement.lang = 'en';
  document.title = 'nib — tablet driver for osu!';
  document.querySelectorAll('[data-en]').forEach(el => el.textContent = el.dataset.en);
  document.querySelectorAll('[data-label]').forEach(el => el.setAttribute('aria-label', el.dataset.label));
  $('.lang [lang=ru]').removeAttribute('aria-current');
  $('.lang [lang=en]').setAttribute('aria-current', 'true');
  $('#guide').href = 'https://github.com/morgunosu/nib#first-run';
  $('#search').placeholder = 'model or USB ID';
}
const tr = (ru,en) => english ? en : ru;
for (const link of document.querySelectorAll('.lang a')) {
  link.addEventListener('click',()=>{ link.hash = location.hash; });
}
const element = (tag,text) => {
  const node = document.createElement(tag);
  if (text != null) node.textContent = text;
  return node;
};

function displayReleases(data) {
  const list = document.createDocumentFragment();
  const root = 'https://github.com/morgunosu/nib/releases/';
  if (!data.stable) return;
  for (const item of [data.stable,data.beta].filter(Boolean)) {
    if (!item.page.startsWith(root+'tag/') || (item.download && !item.download.startsWith(root+'download/'))) return;
  }
  for (const channel of ['stable','beta']) {
    const item = data[channel];
    if (!item) continue;
    const label = channel === 'stable' ? 'stable' : 'beta';
    const title = item.tag + (item.tag.toLowerCase().includes(label) ? '' : ' '+label);
    const link = $('#'+channel);
    link.textContent = title;
    link.href = item.page;
    if (channel === 'stable') $('.download').href = item.download || item.page;
    const row = element('div');
    const notes = element('a', title);
    notes.href = item.page;
    const size = (item.bytes / 1e6).toFixed(1);
    const download = element('a',item.download ? tr('скачать','download')+' ↓ '+size+tr(' МБ',' MB') : tr('к релизу','view release'));
    download.href = item.download || item.page;
    row.append(notes,element('time',item.date),download);
    list.append(row);
  }
  $('#beta').hidden = $('.builds span').hidden = !data.beta;
  $('#downloads').replaceChildren(list);
}

// GitHub Actions updates this same-origin snapshot, even for visitors who cannot reach the API.
async function refreshReleases() {
  if (document.hidden) return;
  try {
    const response = await fetch('releases.json',{cache:'no-cache'});
    if (response.ok) displayReleases(await response.json());
  } catch {
    // Keep the previous data, or the normal GitHub release links on first load.
  }
}
refreshReleases();
setInterval(refreshReleases,600000);
document.addEventListener('visibilitychange',refreshReleases);

const topics = [
  ['area','как подобрать область','finding your area',
   'Выбери монитор и включи lock ratio, чтобы сохранить его пропорции. Сыграй несколько карт с включённым osu! heat + drift. Нажми fit position и проверь предложенный поворот. Голубым отмечены точки, которые nib учёл. Чтобы принять вариант, нажми apply и Ctrl+S.',
   'Pick your monitor and enable lock ratio to keep its proportions. Play a few maps with osu! heat + drift enabled. Choose fit position to preview a new angle. Cyan marks the samples used for the fit. Choose apply, then Ctrl+S to save.'],
  ['buttons','перо, кнопки и нажатие','pen tip and buttons',
   'На странице buttons нажми пером на планшет. Полоса live pressure покажет силу нажатия. Задай порог press at и назначь действия боковым кнопкам. Если кликаешь с клавиатуры, выбери none для кончика пера.',
   'Press the pen against your tablet on the buttons page. Watch live pressure, set the press at threshold and bind the side switches. Set the tip to none if you tap with your keyboard.'],
  ['quiet','как убрать дрожание курсора','reducing cursor jitter',
   'Начни с quiet, strength 5, curve 2 и auto strength. Подержи перо над планшетом, потом медленно подвигай им. Фильтр учится на шуме датчика. Если мелкие поправки даются тяжело, уменьши strength. Сравни один и тот же отрезок в lab → filter replay.',
   'Start with quiet, strength 5, curve 2 and auto strength. Hover, then move slowly to let nib learn the noise level. Lower strength if small adjustments feel heavy. Compare the same movement in lab → filter replay.'],
  ['resample','частота вывода и задержка','output rate and latency',
   'В режиме minimum latency nib отправляет перемещения по мере поступления отчётов. Resample достраивает промежуточные точки. В режиме immediate реальные отчёты проходят сразу. Если курсор пролетает повороты, уменьши prediction. Devocub совмещает вывод по таймеру с подавлением дрожания.',
   'Minimum latency outputs movement as reports arrive. Resample fills in between reports. Immediate sends real reports straight through. Reduce prediction if you overshoot turns. Devocub combines timed output with jitter reduction.'],
  ['lab','тест на прыжках','testing your aim',
   'Открой lab и выбери nib jumps или локальную карту. В snap test веди курсор по кругам без кликов. По результатам проверь, где рука не долетает или перелетает. Area sweep сравнивает несколько размеров области на серии прыжков.',
   'Choose nib jumps or a local beatmap in lab. Follow the circles without clicking in snap test. Check for consistent overshoot or undershoot. Area sweep compares several area sizes across jump sets.'],
  ['miss0','как найти промах в реплее','reviewing misses',
   'Открой результат в stats или last replay в lab. Число промахов берётся из результата, а места nib оценивает по кадрам. При возможном нотлоке нажми watch chain. Пробел ставит просмотр на паузу, стрелки листают кадры. Кнопка practice запускает отрезок карты.',
   'Open a score in stats or use last replay in lab. The score supplies the miss count. Frames give estimated locations. For a possible note lock, open watch chain. Space pauses, arrows step through frames, and practice runs the section again.'],
  ['sources','откуда берётся статистика','where stats come from',
   'В stats → sources укажи папку osu!stable. nib читает локальные реплеи и карты, включая osu!lazer standard. Для локального анализа аккаунт API не нужен. Синхронизация с osu! добавляет данные профиля, лучшие результаты и недавние попытки. Настрой её в приложении через свой OAuth-клиент.',
   'Choose the osu!stable folder in stats → sources. nib reads local replays and maps, including osu!lazer standard. Local analysis works offline. Optional osu! sync adds profile data, top scores and recent attempts. Set it up in the app with your own OAuth client.'],
  ['surface','как проверить поверхность','checking for gaps',
   'В debug выбери scan surface. Проводи пером по всей поверхности сначала рядами, затем столбцами. Повтори проходы в местах пропусков. Если разрыв повторяется, проверь предложенное положение области перед переносом.',
   'In debug, choose scan surface. Sweep across the whole tablet in rows, then columns. Recheck any gaps. If a gap persists, review the suggested area placement before moving it.'],
  ['presets','профили и резервная копия','presets and backups',
   'Сохрани текущую настройку в presets перед экспериментами. Ctrl+S сохраняет изменения активного профиля. Для переноса на другой ПК закрой nib через close all и скопируй %APPDATA%\\nib вместе с presets и stats. Секрет API хранится отдельно в диспетчере учётных данных Windows.',
   'Save the current setup in presets before changing filters. Ctrl+S saves the active profile. To move to another PC, use close all and copy %APPDATA%\\nib including presets and stats. Windows Credential Manager stores the API secret separately.']
];

for (const [shot,ru,en,bodyRu,bodyEn] of topics) {
  const section = element('details');
  const link = element('a',tr('показать в демо','show in demo'));
  link.className = 'more';
  link.href = '#demo/'+shot;
  section.append(element('summary',tr(ru,en)),element('p',tr(bodyRu,bodyEn)),link);
  $('#topics').append(section);
}
