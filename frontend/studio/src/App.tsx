// File: App.tsx
// The app shell - currently just StudioPage, since this chunk ships a single-screen authoring
// tool (no multi-route navigation requirement in this chunk's Deliverables, unlike Console).

import { StudioPage } from './pages/StudioPage';

/** The application root. */
function App() {
  return <StudioPage />;
}

export default App;
