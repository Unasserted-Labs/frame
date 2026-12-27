async function check() {
  const api = window.frameDesktop;
  if (!api?.ready) return;
  const reply = await api.invoke("search", { term: "FRAME", limit: 10 },
    { signal: new AbortController().signal, timeoutMs: 5000 });
  reply?.total.toFixed();
  (await api.call("refresh"))?.toUpperCase();
  (await api.callDialog("refresh"))?.toUpperCase();
  const stop = api.on("progress", value => value.toFixed());
  stop();

  const ticket = await api.invoke("ticket", { id: 42 });
  api.on("updated", value => value?.id.toUpperCase());
  if (ticket) {
    ticket.id.toUpperCase();
    // @ts-expect-error WriteAsString alone does not accept a quoted request ID
    await api.invoke("ticket", ticket);
    // @ts-expect-error Replies always contain a string ID
    ticket.id.toFixed();
  }
  const echoed = await api.invoke("echo", { id: "9007199254740993" });
  if (echoed) await api.invoke("echo", echoed);
  await api.invoke("echo", { id: 42 });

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
  // @ts-expect-error Only dispatcher bindings support callDialog
  await api.callDialog("search");
  // @ts-expect-error Undeclared event
  api.on("other", () => {});
  // @ts-expect-error Event payload is a number
  api.on("progress", value => value.toUpperCase());
}
