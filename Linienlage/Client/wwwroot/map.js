(() => {
  'use strict';
  const base = { x: 75, y: 197, w: 727, h: 661 };
  const defaultExtent = { x: 32, y: 154, right: 845, bottom: 903 };
  // Citywide planning may include Vienna addresses beyond the original station crop.
  const cityExtent = { x: -220, y: -70, right: 1088, bottom: 1010 };
  const scales = [1, 1.25, 1.6, 2, 2.5, 3.2, 4.5, 6.4, 9, 12.8, 18, 25.6, 36, 48];
  const initialized = new WeakSet();
  const fitters = new WeakMap();
  const clamp = (n, low, high) => Math.min(high, Math.max(low, n));

  function initialize(panel) {
    if (!panel || initialized.has(panel)) return;
    const map = panel.querySelector('svg.map');
    const plus = panel.querySelector('[data-map-zoom="in"]');
    const minus = panel.querySelector('[data-map-zoom="out"]');
    const reset = panel.querySelector('[data-map-zoom="reset"]');
    const indicator = panel.querySelector('.map-zoom-level');
    if (!map || !plus || !minus || !reset || !indicator) return;
    initialized.add(panel);
    let box = { ...base };
    let overviewBox = { ...base };
    let extent = defaultExtent;
    let zoom = 0;
    let drag;
    let blockClickUntil = 0;
    let closeDetail = false;
    let labelFrame = 0;
    const maxZoom = () => extent === cityExtent ? scales.length-1 : 5;
    const overlap = (a,b) => a.left-5 < b.right && a.right+5 > b.left && a.top-3 < b.bottom && a.bottom+3 > b.top;

    function placeLabels() {
      labelFrame = 0;
      const frame = map.getBoundingClientRect();
      if(frame.width<=0||frame.height<=0)return;
      const widthScale=Math.min(frame.width/box.w,frame.height/box.h);
      map.style.setProperty('--map-unit',String(1/widthScale));
      map.toggleAttribute('data-walk-detail',closeDetail&&widthScale>=3);
      const b=map.getBoundingClientRect();
      const labels=[...map.querySelectorAll('[data-route-label]')].sort((a,b)=>Number(b.dataset.priority)-Number(a.dataset.priority));
      for(const label of labels)label.removeAttribute('data-label-visible');
      if(!closeDetail||widthScale < .8)return;
      const occupied=[...map.querySelectorAll('[data-route-pin]')].map(pin=>pin.getBoundingClientRect());
      const accepted=[];
      for(const label of labels){
        const text=label.querySelector('text');
        if(!text)continue;
        const bounds=text.getBoundingClientRect();
        if(bounds.left<b.left+5||bounds.right>b.right-5||bounds.top<b.top+6||bounds.bottom>b.bottom-6||
            occupied.some(a=>overlap(a,bounds)))continue;
        occupied.push(bounds);
        accepted.push(label);
      }
      for(const label of accepted)label.setAttribute('data-label-visible','');
    }

    function requestLabels(){
      if(!labelFrame)labelFrame=requestAnimationFrame(placeLabels);
    }
    if(typeof ResizeObserver==='function')new ResizeObserver(requestLabels).observe(map);

    function draw() {
      box.x = clamp(box.x, extent.x, extent.right - box.w);
      box.y = clamp(box.y, extent.y, extent.bottom - box.h);
      map.setAttribute('viewBox', [box.x, box.y, box.w, box.h].map(n => n.toFixed(3)).join(' '));
      plus.disabled = zoom >= maxZoom();
      minus.disabled = zoom <= 0;
      indicator.textContent = Math.round(scales[zoom] * 100) + ' %';
      requestLabels();
    }

    function change(amount) {
      const next = clamp(zoom + amount, 0, maxZoom());
      if (next === zoom) return;
      const w = overviewBox.w / scales[next], h = overviewBox.h / scales[next];
      box = { x: box.x + (box.w - w) / 2, y: box.y + (box.h - h) / 2, w, h };
      zoom = next;
      draw();
    }

    function overview() {
      box = { ...overviewBox };
      zoom = 0;
      draw();
    }

    fitters.set(panel, (points,walk,street)=>{
      closeDetail=Boolean(walk);
      if(!Array.isArray(points)||points.length<2){
        if(extent!==defaultExtent){extent=defaultExtent;overviewBox={...base};overview();}
        return;
      }
      const xx=points.map(p=>p[0]), yy=points.map(p=>p[1]);
      const left=Math.min(...xx), right=Math.max(...xx), top=Math.min(...yy), bottom=Math.max(...yy);
      if(![left,right,top,bottom].every(Number.isFinite))return;
      extent=cityExtent;
      const pad=street?18:walk?24:86, needW=right-left+pad,needH=bottom-top+pad, aspect=base.w/base.h;
      const maxW=Math.min(extent.right-extent.x,(extent.bottom-extent.y)*aspect);
      const overviewW=Math.min(maxW,Math.max(base.w,needW,needH*aspect));
      const overviewH=overviewW/aspect;
      overviewBox={x:(left+right-overviewW)/2,y:(top+bottom-overviewH)/2,w:overviewW,h:overviewH};
      let next=0;
      for(let i=1;i<=(walk?maxZoom():5);i++) if(overviewW/scales[i]>=needW&&overviewH/scales[i]>=needH)next=i;
      const w=overviewW/scales[next], h=overviewH/scales[next];
      box={x:(left+right-w)/2,y:(top+bottom-h)/2,w,h};zoom=next;draw();
    });

    plus.addEventListener('click', () => change(1));
    minus.addEventListener('click', () => change(-1));
    reset.addEventListener('click', overview);
    map.addEventListener('keydown', event => {
      if (event.target !== map || event.ctrlKey || event.metaKey || event.altKey) return;
      const hop = box.w * 0.1;
      switch (event.key) {
        case '+': case '=': change(1); break;
        case '-': change(-1); break;
        case 'Home': case '0': overview(); break;
        case 'ArrowLeft': box.x -= hop; draw(); break;
        case 'ArrowRight': box.x += hop; draw(); break;
        case 'ArrowUp': box.y -= hop; draw(); break;
        case 'ArrowDown': box.y += hop; draw(); break;
        default: return;
      }
      event.preventDefault();
    });

    map.addEventListener('pointerdown', event => {
      if (!event.isPrimary || event.button !== 0 || drag) return;
      const rect = map.getBoundingClientRect();
      const pixelScale = Math.min(rect.width / box.w, rect.height / box.h);
      if (!Number.isFinite(pixelScale) || pixelScale <= 0) return;
      blockClickUntil = 0;
      drag = { id: event.pointerId, px: event.clientX, py: event.clientY,
        x: box.x, y: box.y, pixelScale, moving: false };
      if (event.pointerType === 'mouse') map.focus({ preventScroll: true });
    });
    map.addEventListener('pointermove', event => {
      if (drag?.id !== event.pointerId) return;
      const dx = event.clientX - drag.px, dy = event.clientY - drag.py;
      if (!drag.moving) {
        if (dx ** 2 + dy ** 2 < 36) return;
        drag.moving = true;
        map.setPointerCapture(event.pointerId);
        map.classList.add('is-panning');
      }
      box.x = drag.x - dx / drag.pixelScale;
      box.y = drag.y - dy / drag.pixelScale;
      draw();
    });
    function end(event) {
      if (drag?.id !== event.pointerId) return;
      if (drag.moving) blockClickUntil = performance.now() + 450;
      drag = undefined;
      map.classList.remove('is-panning');
      if (map.hasPointerCapture(event.pointerId)) map.releasePointerCapture(event.pointerId);
    }
    map.addEventListener('pointerup', end);
    map.addEventListener('pointercancel', end);
    map.addEventListener('lostpointercapture', event => {
      // Moving capture from a touched station to the SVG bubbles the station's
      // lostpointercapture event. Only the SVG losing its own capture ends a drag.
      if (event.target === map) end(event);
    });
    map.addEventListener('pointerleave', event => {
      if (drag?.id === event.pointerId && !drag.moving) end(event);
    });
    map.addEventListener('click', event => {
      if (event.detail === 0 || performance.now() > blockClickUntil) return;
      blockClickUntil = 0;
      event.preventDefault();
      event.stopImmediatePropagation();
    }, true);

    draw();
  }

  window.linienlageMap = { initialize, fit:(panel,points,walk,street)=>fitters.get(panel)?.(points,walk,street),
    show:panel=>panel?.scrollIntoView({block:'start'}) };
})();
