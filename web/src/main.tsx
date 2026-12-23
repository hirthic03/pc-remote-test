import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './App';
import { phone } from './phone';
import './style.css';

phone.setLook(phone.look);

createRoot(document.getElementById('root')!).render(<StrictMode><App /></StrictMode>);
if ('serviceWorker' in navigator) void navigator.serviceWorker.register('/sw.js').catch(() => undefined);
