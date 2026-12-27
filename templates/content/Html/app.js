const greeting = document.getElementById("greeting");
const waiting = setTimeout(() => {
  greeting.textContent = "No desktop connection. Start this project with dotnet run.";
}, 5000);

async function showGreeting() {
  clearTimeout(waiting);
  try {
    greeting.textContent = await window.frameDesktop.invoke("greet", "world", { timeoutMs: 5000 });
    await window.frameDesktop.call("mounted");
  } catch (error) {
    greeting.textContent = "Desktop greeting failed (" + (error.code ?? error.message) + ").";
  }
}

if (window.frameDesktop?.ready) showGreeting();
else window.addEventListener("frame-ready", showGreeting, { once: true });
