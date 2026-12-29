// Only loaded when a PDF is opened. The legacy build also runs where the newest features of the language are missing.
import * as pdfjs from 'pdfjs-dist/legacy/build/pdf.mjs';
import worker from 'pdfjs-dist/legacy/build/pdf.worker.min.mjs?url';

pdfjs.GlobalWorkerOptions.workerSrc = worker;

// WebAssembly is left off, as the page's content policy does not allow it; the decoders in JavaScript are fetched from here
// (see vite.config.ts).
export const openPdf = (url: string) => pdfjs.getDocument({ url, wasmUrl: `/assets/pdfjs-${pdfjs.version}/`, useWasm: false });
