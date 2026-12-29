import { useEffect, useState, type RefObject } from 'react';

const most = 5;

/**
 * Lets what is in a box be drawn larger: two fingers on a phone, the wheel with Ctrl (which a touchpad's pinch sends) or a
 * double press on a computer. The size is the box's `--zoom`, and what was under the fingers stays there. Returns the zoom
 * once it has stopped changing, for what must be drawn again to stay sharp.
 */
export function useZoom(box: RefObject<HTMLElement | null>, on: boolean): number {
  const [settled, setSettled] = useState(1);
  useEffect(() => {
    const view = box.current;
    if (!on || !view) {
      return;
    }

    let zoom = 1;
    let span = 0;
    let from = 1;
    let waiting = 0;

    function zoomTo(next: number, x: number, y: number) {
      const to = Math.min(Math.max(next, 1), most);
      const { left, top } = view!.getBoundingClientRect();
      const [across, down] = [x - left, y - top];
      const scrollLeft = ((view!.scrollLeft + across) * to) / zoom - across;
      const scrollTop = ((view!.scrollTop + down) * to) / zoom - down;
      zoom = to;
      view!.style.setProperty('--zoom', String(to));
      view!.scrollLeft = scrollLeft;
      view!.scrollTop = scrollTop;
      clearTimeout(waiting);
      waiting = window.setTimeout(() => setSettled(to), 200);
    }

    const apart = ([one, two]: TouchList) => Math.hypot(one!.clientX - two!.clientX, one!.clientY - two!.clientY);

    function start({ touches }: TouchEvent) {
      if (touches.length === 2) {
        span = apart(touches);
        from = zoom;
      }
    }

    function move(event: TouchEvent) {
      if (event.touches.length === 2 && span > 0) {
        event.preventDefault();
        const [one, two] = event.touches;
        zoomTo((from * apart(event.touches)) / span, (one!.clientX + two!.clientX) / 2, (one!.clientY + two!.clientY) / 2);
      }
    }

    function end({ touches }: TouchEvent) {
      if (touches.length < 2) {
        span = 0;
      }
    }

    function wheel(event: WheelEvent) {
      if (event.ctrlKey) {
        // Else the whole page is zoomed.
        event.preventDefault();
        zoomTo(zoom * Math.exp(-event.deltaY / 200), event.clientX, event.clientY);
      }
    }

    const twice = (event: MouseEvent) => zoomTo(zoom > 1 ? 1 : 2.5, event.clientX, event.clientY);

    view.addEventListener('touchstart', start);
    view.addEventListener('touchmove', move, { passive: false });
    view.addEventListener('touchend', end);
    view.addEventListener('touchcancel', end);
    view.addEventListener('wheel', wheel, { passive: false });
    view.addEventListener('dblclick', twice);
    return () => {
      clearTimeout(waiting);
      view.removeEventListener('touchstart', start);
      view.removeEventListener('touchmove', move);
      view.removeEventListener('touchend', end);
      view.removeEventListener('touchcancel', end);
      view.removeEventListener('wheel', wheel);
      view.removeEventListener('dblclick', twice);
    };
  }, [on]);
  return settled;
}
