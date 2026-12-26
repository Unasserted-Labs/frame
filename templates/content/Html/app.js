async function showGreeting() {
  const message = await window.frameDesktop.call("greet");
  if (!message) return;
  document.getElementById("greeting").textContent = message;
  await window.frameDesktop.call("mounted");
}

if (window.frameDesktop?.ready) showGreeting();
else window.addEventListener("frame-ready", showGreeting, { once: true });
