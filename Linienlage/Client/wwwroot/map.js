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
    let zoom = 1;
    let drag, pinch, stationTap;
    const touches = new Map();
    let blockClickUntil = 0;
    let closeDetail = false;
    let labelFrame = 0;
    const maxZoom = () => extent === cityExtent ? scales.at(-1) : 18;

    // The SVG is letterboxed when the panel and viewBox have different aspect ratios.
    function viewport() {
      const rect = map.getBoundingClientRect();
      const scale = Math.min(rect.width / box.w, rect.height / box.h);
      return scale > 0 ? { scale, cx: rect.left + rect.width / 2, cy: rect.top + rect.height / 2 } : null;
    }
    function mapPoint(x, y, view) {
      return { x: box.x + box.w / 2 + (x - view.cx) / view.scale,
        y: box.y + box.h / 2 + (y - view.cy) / view.scale };
    }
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
      minus.disabled = zoom <= 1;
      const percent = Math.round(zoom * 100) + ' %';
      if (indicator.textContent !== percent) indicator.textContent = percent;
      const thinning = clamp(Math.log2(zoom) / 4, 0, 1);
      map.style.setProperty('--track-width', (4.6 - 3.05 * thinning).toFixed(2));
      map.style.setProperty('--affected-width', (6.1 - 3.7 * thinning).toFixed(2));
      map.style.setProperty('--metro-route-width', (3.25 - 0.9 * thinning).toFixed(2));
      map.style.setProperty('--metro-halo-width', (6.5 - 1.65 * thinning).toFixed(2));
      requestLabels();
    }

    function zoomAt(value, x, y, anchor) {
      const view = viewport();
      if (!view) return;
      zoom = clamp(value, 1, maxZoom());
      const w = overviewBox.w / zoom, h = overviewBox.h / zoom;
      const ratio = w / box.w;
      const point = anchor ?? mapPoint(x, y, view);
      box = { x: point.x - w / 2 - (x - view.cx) * ratio / view.scale,
        y: point.y - h / 2 - (y - view.cy) * ratio / view.scale, w, h };
      draw();
    }

    function change(amount, x, y) {
      const view = viewport();
      if (!view) return;
      const next = amount > 0 ? scales.find(n => n > zoom + 0.001) : scales.slice().reverse().find(n => n < zoom - 0.001);
      zoomAt(next ?? (amount > 0 ? maxZoom() : 1), x ?? view.cx, y ?? view.cy);
    }

    function overview() {
      box = { ...overviewBox };
      zoom = 1;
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
      for(let i=1;i<=(walk?scales.length-1:5);i++) if(overviewW/scales[i]>=needW&&overviewH/scales[i]>=needH)next=i;
      const w=overviewW/scales[next], h=overviewH/scales[next];
      box={x:(left+right-w)/2,y:(top+bottom-h)/2,w,h};zoom=scales[next];draw();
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

    map.addEventListener('wheel', event => {
      if (!event.deltaY || !viewport()) return;
      const pixels = event.deltaY * (event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? map.clientHeight : 1);
      const next = clamp(zoom * Math.exp(clamp(-pixels * (event.ctrlKey ? 0.007 : 0.0025), -0.5, 0.5)), 1, maxZoom());
      // Let ordinary page scrolling resume at the map zoom limits.
      if (next === zoom && !event.ctrlKey) return;
      event.preventDefault();
      if (next !== zoom) zoomAt(next, event.clientX, event.clientY);
    }, { passive: false });
    map.addEventListener('dblclick', event => {
      if (event.target.closest('.station')) return;
      event.preventDefault();
      change(event.shiftKey ? -1 : 1, event.clientX, event.clientY);
    });

    function startDrag(id, x, y, moving = false) {
      const view = viewport();
      if (!view) return;
      drag = { id, px: x, py: y, x: box.x, y: box.y, pixelScale: view.scale, moving };
    }
    function pinchGeometry(ids) {
      const [a, b] = ids.map(id => touches.get(id));
      return { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2,
        distance: Math.max(1, Math.hypot(a.x - b.x, a.y - b.y)) };
    }
    map.addEventListener('pointerdown', event => {
      if (event.button !== 0 || !viewport()) return;
      const { pointerId: id, clientX: x, clientY: y } = event;
      if (event.pointerType === 'touch') {
        if (touches.size >= 2) return;
        touches.set(id, { x, y });
        if (touches.size === 2) {
          const ids = [...touches.keys()];
          const pair = pinchGeometry(ids);
          pinch = { ids, distance: pair.distance, zoom, anchor: mapPoint(pair.x, pair.y, viewport()) };
          drag = undefined;
          for (const pointer of ids) map.setPointerCapture(pointer);
          map.classList.add('is-panning');
          return;
        }
      } else if (!event.isPrimary || drag || pinch) return;
      blockClickUntil = 0;
      stationTap = undefined;
      startDrag(id, x, y);
      if (drag && event.pointerType === 'touch') {
        drag.station = event.target.closest('.station');
        drag.started = performance.now();
      }
      if (event.pointerType === 'mouse') map.focus({ preventScroll: true });
    });
    map.addEventListener('pointermove', event => {
      const { pointerId: id, clientX: x, clientY: y } = event;
      if (touches.has(id)) touches.set(id, { x, y });
      if (pinch) {
        if (!pinch.ids.includes(id)) return;
        const pair = pinchGeometry(pinch.ids);
        zoomAt(pinch.zoom * pair.distance / pinch.distance, pair.x, pair.y, pinch.anchor);
        return;
      }
      if (drag?.id !== id) return;
      const dx = x - drag.px, dy = y - drag.py;
      if (!drag.moving) {
        if (dx ** 2 + dy ** 2 < 36) return;
        drag.moving = true;
        map.setPointerCapture(id);
        map.classList.add('is-panning');
      }
      box.x = drag.x - dx / drag.pixelScale;
      box.y = drag.y - dy / drag.pixelScale;
      draw();
    });
    function end(event) {
      const id = event.pointerId;
      touches.delete(id);
      if (pinch?.ids.includes(id)) {
        pinch = undefined;
        blockClickUntil = performance.now() + 450;
        const remaining = touches.entries().next().value;
        if (remaining) startDrag(remaining[0], remaining[1].x, remaining[1].y, true);
      } else if (drag?.id === id) {
        if (drag.moving) blockClickUntil = performance.now() + 450;
        drag = undefined;
      }
      if (!drag?.moving && !pinch) map.classList.remove('is-panning');
      if (map.hasPointerCapture(id)) map.releasePointerCapture(id);
    }
    map.addEventListener('pointerup', event => {
      const station = drag?.id === event.pointerId && !drag.moving && drag.station;
      const tap = station && event.pointerType === 'touch' && performance.now() - drag.started < 500 &&
        Math.hypot(event.clientX - drag.px, event.clientY - drag.py) < 6 &&
        document.elementFromPoint(event.clientX, event.clientY)?.closest('.station') === station;
      end(event);
      if (tap) {
        // Some browsers omit the generated click after a pinch. Activate a real
        // stationary tap ourselves, but never handle its later native click twice.
        stationTap = { station, until: performance.now() + 450 };
        station.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true }));
      }
    });
    map.addEventListener('pointercancel', end);
    map.addEventListener('lostpointercapture', event => {
      // Ignore the station losing its implicit capture when the SVG takes over.
      if (event.target === map) end(event);
    });
    map.addEventListener('pointerleave', event => {
      if (event.pointerType !== 'touch' && drag?.id === event.pointerId && !drag.moving) end(event);
    });
    map.addEventListener('click', event => {
      const duplicateTap = event.isTrusted && event.detail > 0 &&
        stationTap?.station === event.target.closest('.station') && performance.now() < stationTap.until;
      if (!duplicateTap && (event.detail === 0 || performance.now() > blockClickUntil)) return;
      blockClickUntil = 0;
      event.preventDefault();
      event.stopImmediatePropagation();
    }, true);

    draw();
  }

  window.linienlageMap = { initialize, fit:(panel,points,walk,street)=>fitters.get(panel)?.(points,walk,street),
    show:panel=>panel?.scrollIntoView({block:'start'}) };
})();
