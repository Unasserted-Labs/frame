import React, { useState, useEffect } from 'react';
import { createRoot } from 'react-dom/client';

const bridge = window.frameDesktop;

function Panel() {
  const [fps, setFps] = useState('—');
  const [paused, setPaused] = useState(false);
  useEffect(() => {
    let pending = false;
    const timer = setInterval(async () => {
      if (pending) return;
      pending = true;
      try { setFps(await bridge.call('status')); }
      finally { pending = false; }
    }, 250);
    bridge.call('mounted');
    return () => clearInterval(timer);
  }, []);
  return <main>
    <header>Frame / Overlay</header>
    <section><strong>{fps}</strong><span>frames / sec</span></section>
    <footer>
      <button onClick={() => bridge.call('palette')}>Recolor</button>
      <button onClick={async () => setPaused(await bridge.call('pause') === '1')}>
        {paused ? 'Resume' : 'Pause'}
      </button>
    </footer>
    <p>Drag to orbit · F11 fullscreen</p>
  </main>;
}

const mount = () => createRoot(document.getElementById('app')).render(<Panel />);
if (bridge.ready) mount();
else window.addEventListener('frame-ready', mount, { once: true });
