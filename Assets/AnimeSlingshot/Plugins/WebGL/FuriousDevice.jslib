// Tells the game whether it is played by touch. An iPad's Safari calls itself a Mac, so Unity's own answer misses it.
mergeInto(LibraryManager.library, {
  FuriousTouchScreen: function () {
    if (window.matchMedia && window.matchMedia("(pointer: coarse)").matches) return 1;
    return /Macintosh/.test(navigator.userAgent) && navigator.maxTouchPoints > 1 ? 1 : 0;
  },
});
