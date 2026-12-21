// The player's language, kept by the page so its loading screen (WebGLTemplates/FuriousFuel/index.html) speaks it too.
mergeInto(LibraryManager.library, {
  FuriousLangGet: function () {
    var code = "";
    try { code = localStorage.getItem("furious-fuel-language") || ""; } catch (e) {}
    var size = lengthBytesUTF8(code) + 1, at = _malloc(size);
    stringToUTF8(code, at, size);
    return at;
  },
  FuriousLangSet: function (code) {
    code = UTF8ToString(code);
    try { localStorage.setItem("furious-fuel-language", code); } catch (e) {}
    if (window.FuriousLanguage) window.FuriousLanguage(code);
  },
  FuriousLangBrowser: function () {
    var lang = navigator.language || "";
    var size = lengthBytesUTF8(lang) + 1, at = _malloc(size);
    stringToUTF8(lang, at, size);
    return at;
  },
});
