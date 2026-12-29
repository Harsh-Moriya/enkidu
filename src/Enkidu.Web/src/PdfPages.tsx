import { useEffect, useRef, useState } from 'react';
import type { PDFDocumentLoadingTask, PDFDocumentProxy, RenderTask } from 'pdfjs-dist';

// A canvas with more pixels than this is refused by phones.
const mostPixels = 16_000_000;

/**
 * A PDF's pages under one another. Only those on the screen or a screen away are drawn, as a long file drawn whole would
 * take more memory than a phone gives a page.
 */
export function PdfPages({ url, onFail }: { url: string; onFail: () => void }) {
  const [file, setFile] = useState<{ pdf: PDFDocumentProxy; shape: number }>();
  const [at, setAt] = useState(1);
  const list = useRef<HTMLDivElement>(null);

  useEffect(() => {
    let task: PDFDocumentLoadingTask | undefined;
    let over = false;
    async function open() {
      const { openPdf } = await import('./pdf');
      if (over) {
        return;
      }

      task = openPdf(url);
      const pdf = await task.promise;
      // Pages keep their places before they are drawn, in the first one's shape, which most files have throughout.
      const { width, height } = (await pdf.getPage(1)).getViewport({ scale: 1 });
      setFile({ pdf, shape: width / height });
    }

    void open().catch(() => over || onFail());
    return () => {
      over = true;
      void task?.destroy();
    };
  }, [url]);

  useEffect(() => {
    const view = list.current?.closest('.stage');
    if (!file || !view) {
      return;
    }

    function seen() {
      const middle = view!.getBoundingClientRect().top + view!.clientHeight / 2;
      const pages = [...list.current!.children];
      const under = pages.findIndex(page => page.getBoundingClientRect().bottom > middle);
      setAt(under < 0 ? pages.length : under + 1);
    }

    view.addEventListener('scroll', seen, { passive: true });
    return () => view.removeEventListener('scroll', seen);
  }, [file]);

  if (!file) {
    return null;
  }

  return (
    <>
      <div className="pages" ref={list}>
        {Array.from({ length: file.pdf.numPages }, (_, index) => (
          <Page key={index} pdf={file.pdf} number={index + 1} shape={file.shape} />
        ))}
      </div>
      <span className="pagecount">
        {at} of {file.pdf.numPages}
      </span>
    </>
  );
}

function Page({ pdf, number, shape }: { pdf: PDFDocumentProxy; number: number; shape: number }) {
  const box = useRef<HTMLDivElement>(null);
  const canvas = useRef<HTMLCanvasElement>(null);
  const [near, setNear] = useState(false);
  const [ratio, setRatio] = useState(shape);
  const [width, setWidth] = useState(0);

  // A page enlarged, or on a screen turned or resized, is drawn again for its new width once that stops changing, so that
  // it stays sharp.
  useEffect(() => {
    let waiting = 0;
    let first = true;
    const watch = new ResizeObserver(([entry]) => {
      const wide = entry!.contentRect.width;
      clearTimeout(waiting);
      waiting = window.setTimeout(() => setWidth(wide), first ? 0 : 200);
      first = false;
    });
    watch.observe(box.current!);
    return () => {
      clearTimeout(waiting);
      watch.disconnect();
    };
  }, []);

  useEffect(() => {
    const watch = new IntersectionObserver(([entry]) => setNear(entry!.isIntersecting), {
      root: box.current!.closest('.stage'),
      rootMargin: '100% 0px',
    });
    watch.observe(box.current!);
    return () => watch.disconnect();
  }, []);

  useEffect(() => {
    const shown = canvas.current!;
    if (!near || !width) {
      shown.width = shown.height = 0;
      return;
    }

    let drawing: RenderTask | undefined;
    let over = false;
    async function draw() {
      const page = await pdf.getPage(number);
      if (over) {
        return;
      }

      const natural = page.getViewport({ scale: 1 });
      setRatio(natural.width / natural.height);
      const pixels = Math.min(width * devicePixelRatio, Math.sqrt((mostPixels * natural.width) / natural.height));
      const viewport = page.getViewport({ scale: pixels / natural.width });
      // Drawn aside and then put in place, so that a page being drawn again is not blank meanwhile.
      const aside = Object.assign(document.createElement('canvas'), { width: viewport.width, height: viewport.height });
      drawing = page.render({ canvas: aside, viewport });
      await drawing.promise;
      shown.width = aside.width;
      shown.height = aside.height;
      shown.getContext('2d')!.drawImage(aside, 0, 0);
    }

    // What is left behind is cancelled, and a page that cannot be drawn stays blank among the others.
    void draw().catch(() => {});
    return () => {
      over = true;
      drawing?.cancel();
    };
  }, [near, width]);

  return (
    <div ref={box} role="img" aria-label={`Page ${number} of ${pdf.numPages}`} style={{ aspectRatio: ratio }}>
      <canvas ref={canvas} width={0} height={0} />
    </div>
  );
}
