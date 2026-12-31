// Optional coordinates mark a real control in the current screenshot.
// A time-only transition is used for measured pen input, scrolling and scene changes.
const chapters = [
  ['область','area',[
    ['area','Зелёным отмечены движения пера во время игры. Нажми fit position, чтобы подобрать положение области.','Green shows where the pen moved during play. Choose fit position to preview a new area.',327,710],
    ['fit','Голубые точки участвуют в расчёте. Пунктир показывает предлагаемый поворот.','Cyan samples are used for the fit. The dashed outline previews the proposed rotation.',449,22],
    ['light','Светлая тема сохраняет текущую область и результат подбора.','Light mode keeps your area and the current preview.',128,68]
  ]],
  ['кнопки','buttons',[
    ['buttons','Назначь кончику пера, ластику и боковым кнопкам клавиши или кнопки мыши.','Bind the tip, eraser and pen switches to keys or mouse buttons.'],
    ['pressure','При нажатии загорается кнопка пера. Полоса показывает силу нажатия относительно максимума.','A held pen switch lights up. The bar shows pressure relative to the maximum.',220,68]
  ]],
  ['фильтры','filters',[
    ['filters','SendInput отправляет движения курсора в Windows. Сравни с другим способом вывода.','SendInput sends cursor movements to Windows. Compare it with the other output method.',290,160],
    ['cursor','SetCursorPos напрямую задаёт положение курсора. Если игра теряет движения, верни SendInput.','SetCursorPos positions the pointer directly. Switch back to SendInput if your game misses movement.'],
    ['resample','Resample заполняет промежутки между отчётами пера. В режиме immediate исходные движения проходят сразу.','Resample fills gaps between reports. Immediate passes real movement through as it arrives.'],
    ['quiet','Quiet измеряет шум датчика. В таблице видны накопленные образцы при наведении пера.','Quiet learns sensor noise. The table shows samples collected while hovering.'],
    ['radial','Для сглаживания доступны smooth, radial и radial follow. Сравнивай их по одному.','Try smooth, radial and radial follow one at a time to compare their effects.',302,68]
  ]],
  ['лаборатория','lab',[
    ['lab','Выбери nib jumps или свою карту и запусти snap test. Кликать по кругам не нужно.','Choose nib jumps or your own map and start snap test. Follow the circles without clicking.',260,445],
    ['jumps2650','Тестовая рука ведёт перо к следующей цели. На результат влияют точность и время наведения.','The simulated hand aims at the next target. Both position and timing affect the result.'],
    ['jumps3540','Направление и длина прыжка меняются. Так можно увидеть разницу между осями.','The direction and distance change to reveal differences between axes.'],
    ['labresult','После теста nib оценивает размер и поворот области по местам остановки курсора.','After the test, nib estimates area size and rotation from cursor landings.'],
    ['labheat','Карта приземлений и диаграмма по направлениям показывают, куда уходит рука.','The landing map and direction plot show where your hand tends to drift.'],
    ['trace','Filter replay сравнивает входные и отфильтрованные координаты на одной записи.','Filter replay compares raw and filtered positions on the same recording.',197,122],
    ['time','На графике y / time видно, где отфильтрованная линия отстаёт от пера.','The y / time graph shows where filtered movement trails the pen.']
  ]],
  ['разбор промахов','replay review',[
    ['miss0','Промах на объекте 39. Курсор остановился перед целью. Выбери следующий маркер.','On object 39 the cursor fell short. Select the next marker.',524,271],
    ['miss1','Следующее нажатие попало в круг, пока предыдущая нота оставалась открытой. Нажми watch chain.','The next tap was inside the circle while the earlier object was still open. Choose watch chain.',58,271],
    ['lock0','Начало цепочки. Слева виден путь курсора, справа — нажатые клавиши.','Start of the chain. Follow the cursor on the left and the keys on the right.',738,118],
    ['lock1','На следующей ноте видно, какой объект мог заблокировать попадание.','The next note shows which earlier object may have blocked the hit.',738,144],
    ['lock2','Переходи по одному кадру, чтобы сопоставить момент нажатия и положение пера.','Step through frames to compare key timing with the pen position.',738,170],
    ['lock3','Число промахов берётся из результата игры. Места на карте — оценка по кадрам.','The score supplies the miss count. Replay frames give estimated locations.']
  ]],
  ['статистика','stats',[
    ['days','Выбери игровой день. Справа откроются попытки, время, точность и промахи.','Select a playing day to see attempts, play time, accuracy and misses.',85,266],
    ['attempts','В историю попадают и незавершённые попытки, если они получены через osu! API.','History includes unfinished attempts captured through the osu! API.',111,146],
    ['progress','Белые точки показывают точность за день, зелёная линия — результат за семь игровых дней.','White dots show daily accuracy. The green line combines seven playing days.',267,232],
    ['stars','Сравни сложность пройденных карт по дням.','Compare the difficulty of maps passed each day.',328,232],
    ['form','Форма показывает разницу с твоей обычной точностью на картах похожей сложности.','Form compares your accuracy with your usual scores on similarly difficult maps.',383,232],
    ['duration','Время игры включает записанные незавершённые попытки.','Play time includes recorded unfinished attempts.',455,232],
    ['tries','Посмотри, как менялось количество попыток за день.','See how the number of daily attempts changes.',215,146],
    ['hand','В hand & setups можно сравнить профили и игровые сессии.','Compare profiles and sessions under hand & setups.',383,146],
    ['maps','Открой карту, чтобы увидеть, до какого места доходили попытки.','Open a map to see how far each attempt went.',325,146],
    ['sources','В sources выбери папку osu!stable и при желании подключи синхронизацию osu! API.','Select your osu!stable folder in sources and optionally connect the osu! API.',448,68]
  ]],
  ['диагностика','debug',[
    ['debug','Отчёты пера и обновления курсора считаются отдельно. Значения на этом экране тестовые.','Tablet reports and cursor updates are counted separately. The readings shown here are simulated.',627,111],
    ['surface','Сканирование поверхности нашло повторяющийся разрыв. Зелёная рамка показывает область в обход него.','The surface scan found a recurring gap. The green rectangle suggests a position that avoids it.']
  ]],
  ['профили','presets',[
    ['presets','Сохрани несколько вариантов области и фильтров. Сравни их, загружая по одному.','Save several area and filter combinations and load them one at a time to compare.',619,68]
  ]],
  ['журнал','log',[
    ['log','В журнале видны сообщения ядра. Перед отправкой отчёта проверь содержимое архива.','Read core messages in the log. Review the diagnostic archive before sharing it.',194,817],
    ['about','В окне by morgun есть версия, контакты, лицензии и кнопка сохранения диагностики.','Open by morgun for version information, contact details, licenses and diagnostic export.']
  ]]
];
const frames = chapters.flatMap(([ru,en,items],group)=>items.map(([file,r,e,x,y])=>({
  file, text:tr(r,e), group, x, y, src:'assets/'+file+'.png'
})));
const preview = $('#preview');
const dialog = $('dialog');
const pointer = $('#pointer');
const seek = $('#seek');
const play = $('#play');
let current = 0;
let playing = false;
let timer;
let revision = 0;
seek.max = frames.length;

const controls = chapters.map(([ru,en,items],index)=>{
  const button = element('button');
  button.dataset.shot = items[0][0];
  button.append(element('span',tr(ru,en)),element('small',items.length));
  button.onclick = () => select(frames.findIndex(f=>f.group===index));
  $('.modes').append(button);
  return button;
});

function pause() {
  playing = false;
  clearTimeout(timer);
  pointer.hidden = true;
  pointer.getAnimations().forEach(a=>a.cancel());
  play.setAttribute('aria-pressed','false');
  $('#play span').textContent = tr('запустить демо','play demo');
}
function select(index) {
  pause();
  show((index+frames.length)%frames.length);
}
function fullImage() {
  const image = $('.zoom img');
  image.src = preview.href;
  image.alt = frames[current].text;
  $('.zoom-nav span').textContent = $('#counter').textContent;
  $('.zoom').scrollTo(0,0);
}
async function show(index) {
  const ticket = ++revision;
  current = index;
  const f = frames[index];
  controls.forEach((b,i)=>b.setAttribute('aria-pressed',String(f.group===i)));
  seek.value = index+1;
  $('#counter').textContent = (index+1)+' / '+frames.length;
  $('#caption').textContent = f.text;
  preview.href = f.src;
  const img = $('#preview img');
  img.alt = f.text;
  img.src = f.src;
  if (dialog.open) fullImage();
  if (!playing) return;
  try { await img.decode(); }
  catch { if (revision===ticket) pause(); return; }
  if (ticket!==revision || !playing) return;
  if (frames[index+1]) new Image().src = frames[index+1].src;
  const delay = f.file.startsWith('jumps') ? 1250 : 4200;
  const reduced = matchMedia('(prefers-reduced-motion: reduce)').matches;
  if (f.x && !reduced) {
    // Convert image pixels to CSS coordinates, including the black letterbox.
    const scale = Math.min(img.clientWidth/img.naturalWidth,img.clientHeight/img.naturalHeight);
    pointer.style.left = (img.clientWidth/2+(f.x-img.naturalWidth/2)*scale)+'px';
    pointer.style.top = (img.clientHeight/2+(f.y-img.naturalHeight/2)*scale)+'px';
    pointer.hidden = false;
    pointer.animate([
      {transform:'translate(40px, 32px)',opacity:0},
      {opacity:1,offset:.25},
      {transform:'translate(0,0)',offset:.64},
      {transform:'scale(.72)',offset:.8},
      {transform:'scale(1)',opacity:1}
    ],{duration:1300,delay:delay-1300,fill:'backwards',easing:'ease-out'});
    pointer.classList.remove('click');
    void pointer.offsetWidth;
    pointer.classList.add('click');
  }
  timer=setTimeout(()=>{
    pointer.hidden=true;
    if(index===frames.length-1) pause();
    else show(index+1);
  },delay);
}

play.onclick = ()=>{
  if (playing) return pause();
  playing=true;
  play.setAttribute('aria-pressed','true');
  $('#play span').textContent=tr('пауза','pause');
  show(current===frames.length-1 ? 0 : current);
};
$('#back').onclick = $('.zoom-nav button:first-child').onclick = ()=>select(current-1);
$('#next').onclick = $('.zoom-nav button:last-child').onclick = ()=>select(current+1);
seek.oninput = ()=>select(Number(seek.value)-1);
function enlarge(event) {
  if (!dialog.showModal) return;
  event.preventDefault();
  pause();
  fullImage();
  dialog.showModal();
}
preview.onclick = $('#expand').onclick = enlarge;
dialog.onclick = e=>{ if(e.target===dialog) dialog.close(); };
dialog.onkeydown = e=>{
  if (e.key==='ArrowLeft'||e.key==='ArrowRight') {
    e.preventDefault();
    select(current+(e.key==='ArrowLeft'?-1:1));
  }
};
function jumpToDemo() {
  const index=frames.findIndex(f=>'#demo/'+f.file===location.hash);
  if (index<0) return;
  select(index);
  $('#features').scrollIntoView();
}
show(0);
jumpToDemo();
window.addEventListener('hashchange',jumpToDemo);
document.addEventListener('visibilitychange',()=>{if (document.hidden) pause();});
new IntersectionObserver(entries=>{if (!entries[0].isIntersecting) pause();}).observe(preview);
