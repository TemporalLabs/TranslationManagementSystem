import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

export default defineConfig({

  base: '/',
  plugins: [react()],
  server: {
    proxy: {
         '/api': {
        target: 'https://localhost:7055',
        changeOrigin: true,
        secure: false,
      },
    },
  },
})