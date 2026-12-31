// The drawing is in tablet millimetres. Project it onto the same pixel grid as the pen.
(() => {
  const display = document.querySelector('#tablet');
  const position = document.querySelector('.position');
  const output = display.getContext('2d');
  const buffer = document.createElement('canvas');
  const scale = 3;
  buffer.width = display.width * scale;
  buffer.height = display.height * scale;
  const c = buffer.getContext('2d');
  c.scale(scale, scale);
  output.imageSmoothingEnabled = false;

  const plane = new DOMMatrix([1.05, -.36, .92, .79, 48, 126]);
  const inverse = plane.inverse();
  function path(d, color, width) {
    const p = new Path2D(d);
    if (width) {
      c.lineWidth = width;
      c.strokeStyle = color;
      c.stroke(p);
    } else {
      c.fillStyle = color;
      c.fill(p);
    }
  }
  function rect(x, y, w, h, color, r = 0) {
    c.beginPath();
    c.roundRect(x, y, w, h, r);
    c.fillStyle = color;
    c.fill();
  }
  function circle(x, y, r, color, width) {
    c.beginPath();
    c.arc(x, y, r, 0, 2 * Math.PI);
    c.strokeStyle = color;
    c.lineWidth = width;
    c.stroke();
  }
  function body() {
    const cable = 'M105 92 C70 60 22 99 19 66 S111 47 92 -3';
    for (const [color, width] of [['#55595e', 6], ['#191b1e', 4.5], ['#303237', 2]]) {
      path(cable, color, width);
    }
    const fade = c.createLinearGradient(0,0,0,38);
    fade.addColorStop(0,'#000');
    fade.addColorStop(1,'transparent');
    c.save();
    c.globalCompositeOperation = 'destination-out';
    rect(0,0,130,38,fade);
    c.restore();
    c.save();
    c.transform(plane.a, plane.b, plane.c, plane.d, plane.e, plane.f);
    rect(58,-34,11,20,'#515458',2);
    rect(59,-34,9,20,'#2a2c30',1);
    for (let i = -33; i < -27; i+=2) rect(59,i,9,1,'#101113');
    rect(55,-27,17,13,'#75787a',2);
    rect(55,-25,17,13,'#191a1e',2);
    rect(56,-26,14,9,'#3c3e42',2);
    c.restore();

    // Stacked bevels give the near edge its stepped outline.
    const rim = c.createLinearGradient(10,0,325,0);
    for (const [pos, col] of [[0,'#56585d'],[.07,'#292b30'],[.39,'#36383e'],[.43,'#4a4c50'],[.48,'#18191b'],[.94,'#222326'],[1,'#47494b']]) rim.addColorStop(pos,col);
    for (let i = 10; i >= 0; i--) {
      c.save();
      c.translate(0,i);
      c.transform(plane.a,plane.b,plane.c,plane.d,plane.e,plane.f);
      const edge = i === 10 ? '#616466' : i === 9 || i === 3 ? '#111215' : i === 0 ? '#a5a7a8' : rim;
      rect(-18,-17,188,129,edge,8);
      if (i === 0) {
        const top = c.createLinearGradient(30,-17,100,110);
        top.addColorStop(0,'#414348');
        top.addColorStop(.55,'#2c2d32');
        top.addColorStop(1,'#35363b');
        rect(-17,-16,186,127,'#616368',7);
        rect(-16,-15,184,125,top,6);
        rect(-4,-5,160,105,'#222428',2);
        rect(-3,-4,158,103,'#181b1c',2);
        rect(0,0,152,95,'#1c2420');
        for(let x = 4; x < 152; x += 8) {
          for(let y = 3; y < 95; y += 8) rect(x,y,1.2,1.2,'#58635a');
        }
        path('M0 0H152V95H0Z','#79c956',1.45);
        for (const x of [0,152]) for (const y of [0,95]) rect(x-2,y-2,4,4,'#a5ed78');
        rect(-11,3,3,7,'#17181b',1);
        rect(-11,3,2,5,'#d3ffb8',1);
        for (let j=0;j<8;j++) rect(135+3*j,-10,1,3,'#76787c');
      }
      c.restore();
    }
  }

  function stylus(x,y) {
    c.save();
    c.translate(x,y);
    // Tilt the barrel towards the viewer when the tip approaches the far edge.
    const dx = Math.min(96, display.width - x - 8);
    const dy = Math.min(119, y - 8);
    c.rotate(-Math.atan2(dy,dx));
    c.scale(Math.hypot(dx,dy)/153,1);
    rect(0,-1,15,2,'#ecf1ec');
    path('M4 -1.5L22 -7H146Q153 -7 153 0T146 7H22L4 1.5Z','#909397');
    path('M5 -1L22 -6H146Q152 -6 152 0T146 6H22L5 1Z','#101115');
    path('M5 -1L22 -6H145Q152 -5 151 0H22L5 1Z','#46484e');
    path('M8 -1L22 -5H146L149 -3H22Z','#777b80');
    rect(23,-3,123,6,'#303238');
    rect(25,3,119,2,'#1b1c20');
    rect(27,-7,3,14,'#111317');
    rect(29,-7,3,14,'#88dc60');
    rect(29,2,3,5,'#477d39');
    rect(29,-6,3,3,'#c4ffa3');
    rect(43,-6,37,6,'#101115',2);
    rect(45,-7,33,5,'#74767c',2);
    rect(45,-6,33,5,'#26272b',2);
    rect(60,-6,2,5,'#111216');
    rect(137,-7,2,14,'#101114');
    rect(140,-6,1,12,'#76787c');
    c.restore();
  }

  body();
  const base = document.createElement('canvas');
  base.width = buffer.width;
  base.height = buffer.height;
  base.getContext('2d').drawImage(buffer,0,0);
  const start = {x:96,y:56};
  let trail = [];
  function draw(point) {
    c.clearRect(0,0,display.width,display.height);
    c.drawImage(base,0,0,display.width,display.height);
    c.save();
    c.transform(plane.a,plane.b,plane.c,plane.d,plane.e,plane.f);
    const {x,y} = point;
    if (!trail.length) {
      const stroke = 'M12 68C41 65 39 18 67 24C93 28 46 82 96 56';
      path(stroke,'#35635e',5);
      path(stroke,'#74e6de',2);
      for (const [u,v] of [[12,68],[67,24]]) {
        circle(u,v,9,'#83dcd7',1.5);
        rect(u-1.5,v-1.5,3,3,'#ebfff9');
      }
    } else {
      c.lineCap = 'round';
      c.lineJoin = 'round';
      path('M'+trail.map(p=>p.x+' '+p.y).join('L'),'#74e6de',2);
    }
    path('M'+x+' '+y+'l88 -26l4 10Z','#08090b90');
    circle(x,y,13,'#8ee069',1.5);
    circle(x,y,7,'#ecffe4',2);
    c.restore();
    const tip = plane.transformPoint(point);
    stylus(tip.x,tip.y);
    output.clearRect(0,0,display.width,display.height);
    output.drawImage(buffer,0,0,display.width,display.height);
  }
  draw(start);
  let frame;
  function track(event) {
    const bounds = display.getBoundingClientRect();
    const p = inverse.transformPoint({
      x:(event.clientX-bounds.left)*display.width/bounds.width,
      y:(event.clientY-bounds.top)*display.height/bounds.height
    });
    if (p.x < 0 || p.x > 152 || p.y < 0 || p.y > 95) {
      if (trail.length) reset();
      return;
    }
    trail.push({x:p.x,y:p.y});
    if (trail.length > 100) trail.shift();
    cancelAnimationFrame(frame);
    frame = requestAnimationFrame(()=>{
      draw(p);
      position.textContent = 'x ' + p.x.toFixed(1) + '  y ' + p.y.toFixed(1) + ' mm';
    });
  }
  display.addEventListener('pointermove',track);
  display.addEventListener('pointerdown',track);
  function reset() {
    cancelAnimationFrame(frame);
    trail = [];
    position.textContent = '';
    draw(start);
  }
  display.addEventListener('pointerleave',reset);
  display.addEventListener('pointercancel',reset);
})();
