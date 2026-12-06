const { contextBridge } = require('electron');

contextBridge.exposeInMainWorld('urbexDesktop', {
  isDesktop: true,
  platform: process.platform,
});
