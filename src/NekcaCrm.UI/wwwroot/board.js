// Drag cards between lanes with pointer events. HTML drag and drop does not work inside the Windows app's
// WebView2, so this moves a copy of the card with the mouse (or pen/touch) and tells .NET where it was dropped.
const boards = new WeakMap();

export function init(board, dotnet) {
  dispose(board);
  let drag = null;

  const laneAt = (x, y) => document.elementFromPoint(x, y)?.closest('.lane[data-lane]') ?? null;
  const mark = lane => board.querySelectorAll('.lane.drop').forEach(l => { if (l !== lane) l.classList.remove('drop'); });

  // Double-click: the first click opens the side panel, which narrows the lanes, so the card has moved by the time the
  // second click lands (the browser's dblclick then hits another card, the panel, or nothing). So remember the card
  // the first press was on, and treat a second press close by in time and place as a double-click on that card,
  // wherever it lands now; swallow that press and its click so it can't press whatever is under it now.
  let last = null;
  let quietUntil = 0;
  const swallow = ev => { ev.stopPropagation(); ev.preventDefault(); };
  const second = e => {
    if (e.button !== 0) return;
    const now = performance.now();
    // a third quick press (a triple-click) right after a double-click mustn't open whatever is under it now
    if (now < quietUntil) {
      swallow(e);
      window.addEventListener('click', swallow, { capture: true, once: true });
      return;
    }
    if (last && now - last.t < 500 && Math.hypot(e.clientX - last.x, e.clientY - last.y) < 12) {
      const id = last.id; last = null;
      quietUntil = now + 400;
      swallow(e);
      window.addEventListener('click', swallow, { capture: true, once: true });
      dotnet.invokeMethodAsync('OpenCardLarge', id);
      return;
    }
    const card = e.target.closest?.('.call-card[data-id]');
    last = card && board.contains(card) ? { id: card.dataset.id, t: now, x: e.clientX, y: e.clientY } : null;
  };

  const down = e => {
    if (e.button !== 0) return;
    const card = e.target.closest('.call-card[data-id]');
    if (!card || !board.contains(card)) return;
    drag = { card, id: card.dataset.id, from: card.closest('.lane')?.dataset.lane, x: e.clientX, y: e.clientY, ghost: null };
  };

  const move = e => {
    if (!drag) return;
    if (!drag.ghost) {
      if (Math.hypot(e.clientX - drag.x, e.clientY - drag.y) < 6) return;
      const r = drag.card.getBoundingClientRect();
      drag.dx = drag.x - r.left; drag.dy = drag.y - r.top;
      drag.ghost = drag.card.cloneNode(true);
      drag.ghost.classList.add('drag-ghost');
      drag.ghost.style.width = r.width + 'px';
      document.body.appendChild(drag.ghost);
      drag.card.classList.add('dragging');
      document.body.classList.add('is-dragging');
    }
    e.preventDefault();
    drag.ghost.style.left = (e.clientX - drag.dx) + 'px';
    drag.ghost.style.top = (e.clientY - drag.dy) + 'px';
    const lane = laneAt(e.clientX, e.clientY);
    mark(lane);
    if (lane && lane.dataset.lane !== drag.from) lane.classList.add('drop');
  };

  const end = (e, cancelled) => {
    if (!drag) return;
    const d = drag; drag = null;
    if (!d.ghost) return; // a plain click: let it open the card
    d.ghost.remove();
    d.card.classList.remove('dragging');
    document.body.classList.remove('is-dragging');
    mark(null);
    // the click that follows a drag must not open the card
    window.addEventListener('click', ev => { ev.stopPropagation(); ev.preventDefault(); }, { capture: true, once: true });
    if (cancelled) return;
    const lane = laneAt(e.clientX, e.clientY);
    if (lane && lane.dataset.lane !== d.from) dotnet.invokeMethodAsync('DropCard', d.id, lane.dataset.lane);
  };
  const up = e => end(e, false);
  const cancel = e => end(e, true);
  const key = e => { if (e.key === 'Escape' && drag) end(e, true); };

  window.addEventListener('pointerdown', second, { capture: true });
  board.addEventListener('pointerdown', down);
  window.addEventListener('pointermove', move);
  window.addEventListener('pointerup', up);
  window.addEventListener('pointercancel', cancel);
  window.addEventListener('keydown', key);
  boards.set(board, () => {
    window.removeEventListener('pointerdown', second, { capture: true });
    board.removeEventListener('pointerdown', down);
    window.removeEventListener('pointermove', move);
    window.removeEventListener('pointerup', up);
    window.removeEventListener('pointercancel', cancel);
    window.removeEventListener('keydown', key);
  });
}

export function dispose(board) {
  boards.get(board)?.();
  boards.delete(board);
}
