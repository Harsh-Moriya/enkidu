import react from '@vitejs/plugin-react';
import { readFileSync } from 'node:fs';
import { defineConfig, type Plugin } from 'vite';

// The decoders of scanned pages that need no WebAssembly, which pdf.js fetches by name, and their licences. Its version
// is in the folder's name, as these are cached like the other assets. Its fonts are left out: fonts a file does not carry
// are drawn with the device's own.
function pdfDecoders(): Plugin {
  return {
    name: 'pdf-decoders',
    apply: 'build',
    generateBundle() {
      const from = 'node_modules/pdfjs-dist';
      const { version } = JSON.parse(readFileSync(`${from}/package.json`, 'utf8'));
      for (const name of ['openjpeg_nowasm_fallback.js', 'jbig2_nowasm_fallback.js', 'LICENSE_OPENJPEG', 'LICENSE_PDFJS_OPENJPEG', 'LICENSE_JBIG2', 'LICENSE_PDFJS_JBIG2']) {
        this.emitFile({ type: 'asset', fileName: `assets/pdfjs-${version}/${name}`, source: readFileSync(`${from}/wasm/${name}`) });
      }
    },
  };
}

// The build is put inside the enkidu program, which serves it from the root of the web app's listener.
export default defineConfig({
  plugins: [react(), pdfDecoders()],
  // React changes far less often than the app, so in a file of its own an update does not fetch it again.
  build: { rolldownOptions: { output: { codeSplitting: { groups: [{ name: 'react', test: /node_modules[\\/](react|react-dom|scheduler)[\\/]/ }] } } } },
});
