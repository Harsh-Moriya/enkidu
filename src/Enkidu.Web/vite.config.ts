import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';

// The build is put inside the enkidu program, which serves it from the root of the web app's listener.
export default defineConfig({ plugins: [react()] });
