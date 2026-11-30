const { contextBridge, ipcRenderer } = require("electron");

contextBridge.exposeInMainWorld("ctrl", {
  onWheel: (fn) => ipcRenderer.on("wheel", (_event, data) => fn(data)),
  onInit: (fn) => ipcRenderer.on("dialog-init", (_event, data) => fn(data)),
  result: (value) => ipcRenderer.send("dialog-result", value),
  pick: (point) => ipcRenderer.send("wheel-pick", point),
  pickRelease: () => ipcRenderer.send("wheel-release"),
});
