# Native file dialogs

Use `window.Choose(Picker.File)` to open an existing file and `window.Choose(Picker.Folder)` to select a directory. To choose where to save a new file, use `window.ChooseSaveFile("Notes.txt")`. Omit the argument for the system default. A suggested name is a filename without a directory.

The built-in providers use a Windows common item dialog, an AppKit save panel or a GTK file chooser. Each asks for confirmation before selecting an existing file for replacement. FRAME returns a path and leaves writing to the application. Handle errors such as insufficient permissions and a directory disappearing after selection.

Run the dialog on the dispatcher. A short synchronous binding can ask the user for a destination while keeping the actual path in .NET.

```csharp
if (app.Features.HasFlag(Features.SaveFile))
{
    window.Bind("exportNotes", () =>
    {
        var path = window.ChooseSaveFile("Notes.txt");
        if (path is null) return null;
        QueueExport(path);
        return "queued";
    });
}
```

Here `QueueExport` is the application's own export queue. Take a snapshot of the data before enqueueing, handle write failures in the worker and avoid returning sensitive paths to the page. Call the command from an explicit user action.

```js
async function exportNotes() {
  try {
    const result = await window.frameDesktop.callDialog("exportNotes");
    if (result === null) return "No destination selected";
    return "Export queued";
  } catch (error) {
    if (error.code === "busy") return "Another operation is in progress";
    return "Check export status before trying again";
  }
}
```

Once the host signals that it is opening a picker, the bridge stops the two-minute dispatch timer for that call. The user can leave the dialog open. A lost reply cannot establish whether the handler already queued an export. Check application state before repeating any operation with side effects. See [dispatcher commands](bridge.md#dispatcher-commands) for the error and compatibility rules.

Launching a dialog enters a nested event loop. A cancelled dialog, a closed or replaced owner, a navigation accepted during the dialog, or a pending shutdown returns null. A vetoed navigation preserves the result. If application data can change without a navigation, capture its revision before the dialog and recheck it before writing. Avoid opening another dialog until the first completes. Custom providers can advertise `Features.Dialogs` for opening files and folders and separately implement `INativeWindow.ChooseSaveFile` and advertise `Features.SaveFile` for saving.
