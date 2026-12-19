const extensionApi = globalThis.browser ?? globalThis.chrome;
const extensionMenus = extensionApi.menus ?? extensionApi.contextMenus;
const nativeHost = "com.videoindirici.desktop";
