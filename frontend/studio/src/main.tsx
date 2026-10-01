// File: main.tsx
// Vite/React entry point - mounts App into #root, identical bootstrap shape to frontend/console's
// own main.tsx.
import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import App from './App.tsx'

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
)
