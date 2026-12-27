async function check() {
  const api = window.frameDesktop;
  if (!api?.ready) return;
  const reply = await api.invoke("search", { term: "FRAME", limit: 10 },
    { signal: new AbortController().signal, timeoutMs: 5000 });
  reply?.total.toFixed();
  (await api.call("refresh"))?.toUpperCase();
  const stop = api.on("progress", value => value.toFixed());
  stop();

  // @ts-expect-error Missing constructor argument
  await api.invoke("search", { term: "FRAME" });
  // @ts-expect-error Incorrect request type
  await api.invoke("search", { term: "FRAME", limit: "10" });
  // @ts-expect-error Incorrect command name
  await api.invoke("serach", { term: "FRAME", limit: 10 });
  // @ts-expect-error Use the JSON name, not the C# property
  reply?.count;
  // @ts-expect-error Only synchronous bindings support call
  await api.call("search");
  // @ts-expect-error Undeclared event
  api.on("other", () => {});
  // @ts-expect-error Event payload is a number
  api.on("progress", value => value.toUpperCase());
}
