/**
 * File: App.tsx
 * The app's composition root: wires `AuthProvider` (session), `ClientProvider` (real HTTP
 * clients, per DIP), and the router together. No business logic lives here.
 */
import { RouterProvider } from 'react-router-dom';
import { AuthProvider } from './auth/AuthContext';
import { ClientProvider } from './clients/ClientProvider';
import { router } from './router';

/** Renders the whole authenticated console app. */
function App() {
  return (
    <AuthProvider>
      <ClientProvider>
        <RouterProvider router={router} />
      </ClientProvider>
    </AuthProvider>
  );
}

export default App;
