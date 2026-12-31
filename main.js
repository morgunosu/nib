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
  $('#search').placeholder = 'model or brand';
}

const preview = $('#preview');
const shots = document.querySelectorAll('[data-shot]');
for (const button of shots) {
  button.addEventListener('click', () => {
    for (const item of shots) item.setAttribute('aria-pressed', String(item === button));
    preview.href = 'assets/' + button.dataset.shot + '.png';
    const image = preview.querySelector('img');
    image.src = preview.href;
    image.alt = 'nib / ' + button.dataset.shot;
  });
}

const dialog = $('dialog');
function enlarge(event) {
  if (!dialog.showModal) return;
  event.preventDefault();
  const image = dialog.querySelector('img');
  image.src = preview.href;
  image.alt = preview.querySelector('img').alt;
  dialog.showModal();
  $('.zoom').scrollTo(0,0);
}
preview.addEventListener('click', enlarge);
$('figcaption').addEventListener('click', enlarge);
dialog.addEventListener('click', event => {
  if (event.target === dialog) dialog.close();
});

const search = $('#search');
const results = $('#results');
const normalize = value => value.toLowerCase().replace(/[^a-z0-9а-яё]/g,'');
const examples = ['Wacom CTL-472','Wacom CTL-480','XP-Pen Star G640','Huion H420'];
function listTablets() {
  const words = search.value.trim().split(/\s+/).map(normalize).filter(Boolean);
  const matches = words.length
    ? tablets.filter(([name]) => words.every(word => normalize(name).includes(word)))
    : tablets.filter(([name]) => examples.includes(name));
  results.replaceChildren();
  results.scrollTop = 0;
  if (!matches.length) {
    results.textContent = english ? 'No match. Try just the model number.' : 'Модель не найдена. Попробуй ввести только номер.';
    return;
  }
  for (const [name,w,h] of matches) {
    const row = document.createElement('div');
    row.className = 'result';
    const size = document.createElement('span');
    size.textContent = w + ' × ' + h + (english ? ' mm' : ' мм');
    row.append(name,size);
    results.append(row);
  }
}
search.addEventListener('input',listTablets);
listTablets();
