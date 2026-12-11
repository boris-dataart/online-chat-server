import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { BrowserRouter } from 'react-router';
import { ApiContext, createApiClient } from './api/client';
import { App } from './app/App';
import './styles/tokens.css';
import './styles/base.css';

const api = createApiClient((input, init) => window.fetch(input, init));
const root = document.getElementById('root');
if (!root) throw new Error('Missing #root element.');

createRoot(root).render(
  <StrictMode>
    <ApiContext.Provider value={api}>
      <BrowserRouter>
        <App />
      </BrowserRouter>
    </ApiContext.Provider>
  </StrictMode>,
);
