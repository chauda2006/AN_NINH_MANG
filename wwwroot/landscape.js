// A small, deterministic illustration. No external images, fonts or animation.
(() => {
  const canvas = document.querySelector('.auth-landscape canvas');
  if (!canvas) return;
  const ctx = canvas.getContext('2d');
  if (!ctx) return;
  function paint() {
    const { clientWidth: w, clientHeight: h } = canvas;
    if (!w || !h) return;
    const scale = Math.min(devicePixelRatio, 1600 / Math.max(w,h));
    canvas.width = Math.round(w * scale);
    canvas.height = Math.round(h * scale);
    ctx.scale(scale,scale);
    let seed = 813;
    const rand = () => ((seed = (1664525 * seed + 1013904223) >>> 0) / 4294967296);
    const gradient = (top, bottom, colors) => {
      const g = ctx.createLinearGradient(0, top*h, 0, bottom*h);
      colors.forEach((c,i) => g.addColorStop(i/(colors.length-1), c));
      return g;
    };
    const circle = (x,y,r,color) => {
      ctx.fillStyle = color;
      ctx.beginPath(); ctx.arc(x,y,r,0,Math.PI*2); ctx.fill();
    };
    const unit = Math.min(w, h*.92);
    const night = document.documentElement.dataset.theme === 'dark';
    ctx.fillStyle = gradient(0,.52,night ? ['#102c37','#2e5561','#85a998'] : ['#dce8d7','#f6edc8','#ffdb96']);
    ctx.fillRect(0,0,w,h);
    const sx = w*.675, sy = h*.304, radius = unit*.103;
    const glow = ctx.createRadialGradient(sx,sy,0,sx,sy,radius*3.8);
    glow.addColorStop(0, night ? '#c3e9f579' : '#fffbe0'); glow.addColorStop(1,night ? '#aac7e000' : '#ffeba000');
    circle(sx,sy,radius*3.8,glow);
    circle(sx,sy,radius,'#fffef0');
    // Fine streaks of cloud and a flight of swifts.
    for (let i=0; i<42; i++) {
      const x=rand()*w, y=(.155+rand()*.23)*h;
      ctx.fillStyle=night ? '#b4d4dd14' : '#fffef141';
      ctx.beginPath(); ctx.ellipse(x,y,rand()*w*.19,rand()*h*.002,0,0,Math.PI*2); ctx.fill();
    }
    for (const [x,y,size,tilt] of [[.26,.273,1,-.21],[.33,.242,.73,.16],[.375,.28,.47,-.36],[.435,.226,.5,-.18],[.22,.31,.52,.1]]) {
      ctx.save(); ctx.translate(w*x,h*y); ctx.rotate(tilt);
      const k = unit * .022 * size;
      ctx.scale(k,k); ctx.beginPath(); ctx.moveTo(-1,-.28);
      ctx.quadraticCurveTo(-.36,-.31,0,0); ctx.quadraticCurveTo(.34,-.42,1,-.37);
      ctx.quadraticCurveTo(.34,-.26,0,.2); ctx.quadraticCurveTo(-.48,-.17,-1,-.28);
      ctx.fillStyle=night ? '#132d36' : '#344f3f'; ctx.fill(); ctx.restore();
    }
    // A conifer silhouette with irregular tiers of branches.
    function pine(x,y,height) {
      const half = height*(.105+rand()*.091);
      const left = [];
      ctx.moveTo(x,y-height);
      for (const side of [1,-1]) {
        const point = side === 1 ? (px,py) => ctx.lineTo(px,py) : (px,py) => left.push([px,py]);
        for (let i=1; i<=10; i++) {
          const width = half*side*(.16+i*.084)*(.7+rand()*.5);
          const top = y-height*(1-i*.089);
          point(x+width*.5,top-height*.041);
          point(x+width,top);
          point(x+width*.47,top-height*.008);
        }
        point(x+side*height*.014,y);
      }
      for (const [px,py] of left.reverse()) ctx.lineTo(px,py);
      ctx.closePath();
    }
    // Subdivide each ridge to add small rocky outcrops without visible repetition.
    function ridge(points, color, rough, trees = 0, bottom = 1) {
      const line = [];
      function section(x,a,end,b,amp) {
        if (end-x < 1.2) { line.push([x,a]); return; }
        const mid = (x+end)/2, m = (a+b)/2+(rand()-.5)*amp;
        section(x,a,mid,m,amp*.61); section(mid,m,end,b,amp*.61);
      }
      for(let i=1; i<points.length; i++) {
        const [x,a] = points[i-1], [end,b] = points[i];
        section(x*w,a*h,end*w,b*h,rough*h);
      }
      ctx.fillStyle=color; ctx.beginPath(); ctx.moveTo(points[0][0]*w,bottom*h);
      for (const [x,y] of line) ctx.lineTo(x,y);
      ctx.lineTo(points.at(-1)[0]*w,points.at(-1)[1]*h); ctx.lineTo(points.at(-1)[0]*w,h*bottom); ctx.closePath(); ctx.fill();
      if (!trees) return;
      ctx.beginPath();
      let next=0;
      for(const [x,y] of line) {
        if(x<next) continue;
        const height = Math.min(unit*trees*(.25+rand()*.82), Math.max(0,(bottom*h-y)*1.8));
        pine(x,y+height*.14,height);
        next=x+height*.078;
      }
      ctx.fill();
    }
    if (night) {
      for (let i=0;i<115;i++) {
        const x=rand()*w, y=rand()*h*.35;
        if (Math.hypot(x-sx,y-sy)>radius*1.3) circle(x,y,.25+rand()*.9,'#fffce89a');
      }
    }
    ctx.save();
    if (night) ctx.filter='brightness(.55) hue-rotate(70deg) saturate(.66)';
    ridge([[0,.34],[.14,.367],[.32,.31],[.47,.383],[.55,.35],[.65,.39],[.86,.32],[1,.35]],'#d6ce98',.032);
    ridge([[0,.3],[.23,.386],[.38,.371],[.53,.433],[.7,.407],[.87,.37],[1,.294]],gradient(.31,.5,['#9fad80','#eff0b8']),.027);
    ridge([[0,.445],[.23,.398],[.38,.457],[.54,.471],[.77,.39],[.88,.405],[1,.363]],gradient(.38,.51,['#729776','#c0cb97']),.018,.012);
    ridge([[0,.396],[.17,.45],[.35,.476],[.59,.518],[.82,.464],[1,.426]],gradient(.39,.544,['#4e8066','#a6b98a']),.009,.03);
    // Still water and scattered sunlight below the pass.
    ctx.filter='none';
    ctx.fillStyle=gradient(.535,.74,night ? ['#80928b','#465e65','#273e47'] : ['#fcf1bf','#8eb298','#416d59']);
    ctx.fillRect(0,.535*h,w,.22*h);
    for(let i=0;i<450;i++) {
      const x = rand(), y = rand();
      ctx.fillStyle = Math.abs(x-.665) < .025+rand()*.08 ? '#fff7cecd' : night ? '#d7efee30' : '#f8f4cb57';
      ctx.fillRect(x*w,(.536+y*.175)*h,(.002+.049*rand())*w,.3+rand()*1.5);
    }
    if (night) ctx.filter='brightness(.55) hue-rotate(70deg) saturate(.66)';
    ridge([[0,.454],[.19,.495],[.31,.528],[.44,.538],[.55,.565],[.61,.576]],gradient(.45,.576,['#2e654e','#669071']),.008,.025,.576);
    ridge([[.38,.628],[.52,.597],[.68,.587],[.8,.531],[.89,.51],[1,.47]],gradient(.46,.63,['#29604d','#507e61']),.009,.043,.628);
    ridge([[0,.54],[.13,.582],[.27,.603],[.42,.645],[.58,.657],[.7,.683]],'#235940',.008,.056,.683);
    ctx.restore();
    ridge([[0,.704],[.21,.718],[.44,.742],[.7,.695],[.87,.626],[1,.614]],gradient(.51,.85,['#164b3e','#09372d']),.015,.125);
    ctx.fillStyle = '#103f32'; ctx.beginPath();
    for (const [x,y,t] of [[.03,.8,.47],[.125,.77,.31],[.19,.78,.235],[.89,.754,.346],[.96,.72,.46],[.8,.77,.24]]) {
      pine(w*x,h*y,unit*t);
    }
    ctx.fill();
    ridge([[0,.692],[.18,.747],[.41,.785],[.7,.752],[1,.686]],gradient(.67,1,['#0a362d','#092c26']),.015,.093);
    ctx.fillStyle=gradient(.67,.93,['#0b302700','#092f29c9','#092f29']);
    ctx.fillRect(0,h*.67,w,h*.34);
    // Fine paper grain, generated once per canvas size.
    const grain = document.createElement('canvas');
    grain.width = grain.height = 150;
    const grainCtx = grain.getContext('2d');
    const pixels = grainCtx.createImageData(150,150);
    for (let i=0; i<pixels.data.length; i+=4) {
      pixels.data[i]=pixels.data[i+1]=pixels.data[i+2]=rand()>.5?255:0;
      pixels.data[i+3]=rand()*12;
    }
    grainCtx.putImageData(pixels,0,0);
    ctx.fillStyle=ctx.createPattern(grain,'repeat'); ctx.fillRect(0,0,w,h);
  }
  new ResizeObserver(paint).observe(canvas);
  new MutationObserver(paint).observe(document.documentElement,{attributes:true,attributeFilter:['data-theme']});
})();
