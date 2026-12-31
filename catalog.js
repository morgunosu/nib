const search = $('#search');
const results = $('#results');
const device = $('#device');
const normalize = value => value.toLowerCase().replace(/[^a-z0-9а-яё]/g,'');
const examples = ['Wacom CTL-472','Wacom CTL-480','XP-Pen Star G640','Huion H420'];
const hex = n => n.toString(16).padStart(4,'0').toUpperCase();
const usb = id => hex(id.vid)+':'+hex(id.pid);
const units = tr(' мм',' mm');
const sizeOf = t => t.area[0]+' × '+t.area[1]+units;
const slug = t => encodeURIComponent(t.name);
let showAll = false;
let selected = null;

function showDevice(t) {
  selected = t;
  device.replaceChildren();
  device.hidden = !t;
  for (const row of results.children) row.setAttribute('aria-expanded',String(row.dataset.name === t?.name));
  if (!t) return;
  const heading = element('h3',t.name);
  heading.tabIndex = -1;
  const close = element('button',tr('закрыть','close'));
  close.onclick = () => {
    history.replaceState(null,'','#devices');
    showDevice(null);
    search.focus();
  };
  const dt = element('dl');
  const field = (key,value) => dt.append(element('dt',key),element('dd',value));
  field(tr('статус','status'),t.verified ? tr('проверено на устройстве','hardware tested') : tr('есть конфигурация','configuration available'));
  field(tr('рабочая область','active area'),sizeOf(t));
  field(tr('координаты X × Y','X × Y range'),t.area.slice(2).join(' × '));
  field(tr('шаг X × Y','X × Y step'),[0,1].map(i=>+(1000*t.area[i]/t.area[i+2]).toFixed(2)).join(' × ')+tr(' мкм',' µm'));
  field(tr('разрешение X × Y','resolution X × Y'),[0,1].map(i=>Math.round(25.4*t.area[i+2]/t.area[i])).join(' × ')+' LPI');
  field(tr('давление пера','pen pressure'),'0 … '+t.pressure);
  field(tr('уровни с нулём','levels including zero'),t.pressure+1);
  field(tr('кнопки пера','pen buttons'),t.buttons);
  field(tr('кнопки планшета','tablet buttons'),t.aux);
  field('USB VID:PID',[...new Set(t.ids.map(usb))].join(', '));
  const technical = element('details');
  technical.append(element('summary',tr('отчёты HID и инициализация','HID reports and initialization')));
  const report = n => n < 0 ? '*' : String(n);
  function endpoint(id,aux) {
    const title = (aux ? tr('кнопки','keys') : tr('перо','pen')) + ' · ' + usb(id) + ' · ' + (id.parser || id.kind);
    technical.append(element('h4',title));
    const text = [tr('вход / выход','input / output')+'  '+report(id.input)+' / '+report(id.output)+tr(' байт',' bytes')];
    if (!aux) text.push(tr('интерфейс','interface')+'  '+report(id.interface));
    if (id.strings.length) text.push('strings  '+id.strings.join(', '));
    for (const [index,pattern] of id.patterns || []) text.push('match '+index+'  '+pattern);
    for (const key of ['features','writes']) {
      for (const bytes of id[key] || []) text.push(key+'  '+bytes.map(n=>hex(n).slice(-2)).join(' '));
    }
    technical.append(element('pre',text.join('\n')));
  }
  t.ids.forEach(id=>endpoint(id,false));
  t.extra.forEach(id=>endpoint(id,true));
  technical.append(element('p',tr('* — без ограничения. Пауза перед feature-отчётом ','* means unrestricted. Delay before a feature report ')+t.delay+tr(' мс.',' ms.')));
  const note = tr('Частоту отчётов проверь в debug при движении пера. В каталоге она не указана.','Move your pen and check debug for the actual report rate. The catalog does not specify it.');
  const link = element('a',tr('ссылка на модель','model link'));
  link.href='#tablet/'+slug(t);
  link.className='more';
  device.append(close,heading,dt,technical,element('p',note),link);
  heading.focus({preventScroll:true});
  if (device.getBoundingClientRect().bottom > innerHeight) device.scrollIntoView({block:'start'});
}

function listTablets() {
  const hardware = search.value.match(/VID[_:= ]*([a-f\d]{4}).*PID[_:= ]*([a-f\d]{4})/i);
  const query = hardware ? hardware[1]+hardware[2] : search.value.trim().replace(/\b0x/gi,'');
  const words = query.split(/\s+/).map(normalize).filter(Boolean);
  const matches = words.length
    ? tablets.filter(t => {
      const ids = [...t.ids,...t.extra].map(id=>normalize(usb(id)));
      return words.every(word=>normalize(t.name).includes(word)||(word.length>=4 && ids.some(id=>id.includes(word))));
    })
    : showAll ? tablets : examples.map(name=>tablets.find(t=>t.name===name)).filter(Boolean);
  results.replaceChildren();
  $('#matches').textContent = matches.length ? (showAll||words.length ? tr('найдено ','matches ')+matches.length : tr('примеры моделей','example models')) : tr('Не найдено. Введи только номер модели.','No match. Try just the model number.');
  $('#all').textContent = showAll && !words.length ? tr('показать примеры','show examples') : tr('все модели','all models')+' ('+tablets.length+')';
  for (const t of matches) {
    const row = element('button');
    row.className='result';
    row.dataset.name=t.name;
    row.setAttribute('aria-expanded',String(t===selected));
    row.setAttribute('aria-controls','device');
    row.append(element('b',t.name),element('span',sizeOf(t)));
    row.onclick = () => {
      const next = selected === t ? null : t;
      history.replaceState(null,'',next ? '#tablet/'+slug(t) : '#devices');
      showDevice(next);
    };
    results.append(row);
  }
  results.scrollTop = 0;
}
function clearDevice() {
  if (selected) {
    showDevice(null);
    history.replaceState(null,'','#devices');
  }
}
$('#all').onclick = () => {
  clearDevice();
  showAll = !showAll || !!search.value;
  search.value='';
  listTablets();
  search.focus();
};
search.oninput = () => {
  clearDevice();
  listTablets();
};
function openTablet() {
  if (!location.hash.startsWith('#tablet/')) return;
  const t=tablets.find(t=>'#tablet/'+slug(t)===location.hash);
  if (!t) return;
  search.value=t.name;
  listTablets();
  showDevice(t);
  $('#devices').scrollIntoView();
}
listTablets();
openTablet();
window.addEventListener('hashchange',openTablet);
