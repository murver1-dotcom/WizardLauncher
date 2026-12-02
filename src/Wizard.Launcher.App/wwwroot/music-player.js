// layer: frontend | responsibility: top-left music player — drop-in folder, shuffle bag, prev/next/play
(function (global) {
  "use strict";

  function authHeaders() {
    return { "X-Wizard-Token": global.__WIZARD_TOKEN || "" };
  }

  async function musicFetch(path) {
    var res = await fetch("/v1" + path, { headers: authHeaders() });
    if (!res.ok) {
      var text = await res.text();
      var message = text;
      try {
        var body = JSON.parse(text);
        message = body.message || body.error || text;
      } catch (_) { /* keep raw */ }
      throw new Error(message || ("HTTP " + res.status));
    }
    return res;
  }

  /** Shuffle bag: every track once per cycle; no immediate repeat when the bag refills. */
  function ShuffleBag(ids) {
    this._pool = (ids || []).slice();
    this._bag = [];
    this._last = null;
    this.refill();
  }

  ShuffleBag.prototype.setPool = function (ids) {
    this._pool = (ids || []).slice();
    this._last = null;
    this.refill();
  };

  Object.defineProperty(ShuffleBag.prototype, "size", {
    get: function () { return this._pool.length; }
  });

  Object.defineProperty(ShuffleBag.prototype, "remainingInCycle", {
    get: function () { return this._bag.length; }
  });

  ShuffleBag.prototype.refill = function () {
    var bag = this._pool.slice();
    var i, j, tmp;
    for (i = bag.length - 1; i > 0; i--) {
      j = Math.floor(Math.random() * (i + 1));
      tmp = bag[i];
      bag[i] = bag[j];
      bag[j] = tmp;
    }
    if (bag.length > 1 && this._last && bag[bag.length - 1] === this._last) {
      j = Math.floor(Math.random() * (bag.length - 1));
      tmp = bag[bag.length - 1];
      bag[bag.length - 1] = bag[j];
      bag[j] = tmp;
    }
    this._bag = bag;
  };

  ShuffleBag.prototype.next = function () {
    if (this._pool.length === 0) return null;
    if (this._bag.length === 0) this.refill();
    var id = this._bag.pop() || null;
    if (id) this._last = id;
    return id;
  };

  function MusicPlayer(host) {
    this.host = host;
    this.tracks = new Map();
    this.bag = new ShuffleBag([]);
    this.history = [];
    this.currentId = null;
    this.enabled = false;
    this._blobUrl = null;
    this._busy = false;
    this._audio = document.createElement("audio");
    this._audio.preload = "auto";
    this._audio.volume = 1;
    this._audio.muted = false;
    var self = this;
    this._audio.addEventListener("ended", function () { self.next(true); });
    this._audio.addEventListener("error", function () { self._setStatus("ошибка трека"); });
    this._audio.addEventListener("play", function () { self._paint(); });
    this._audio.addEventListener("pause", function () { self._paint(); });
    this._build();
    this._paint();
  }

  MusicPlayer.prototype._build = function () {
    var self = this;
    this.host.replaceChildren();
    this.host.classList.add("music-player");
    this.host.setAttribute("role", "group");
    this.host.setAttribute("aria-label", "Музыкальный плеер");

    this.btnPrev = document.createElement("button");
    this.btnPrev.type = "button";
    this.btnPrev.className = "music-player__btn";
    this.btnPrev.title = "Назад";
    this.btnPrev.setAttribute("aria-label", "Предыдущий трек");
    this.btnPrev.textContent = "⏮";
    this.btnPrev.addEventListener("click", function (e) {
      e.preventDefault();
      e.stopPropagation();
      self.prev();
    });

    this.btnPlay = document.createElement("button");
    this.btnPlay.type = "button";
    this.btnPlay.className = "music-player__btn music-player__btn--play";
    this.btnPlay.title = "Play / pause";
    this.btnPlay.setAttribute("aria-label", "Play or pause");
    this.btnPlay.addEventListener("click", function (e) {
      e.preventDefault();
      e.stopPropagation();
      self.toggle();
    });

    this.btnNext = document.createElement("button");
    this.btnNext.type = "button";
    this.btnNext.className = "music-player__btn";
    this.btnNext.title = "Вперёд";
    this.btnNext.setAttribute("aria-label", "Следующий трек");
    this.btnNext.textContent = "⏭";
    this.btnNext.addEventListener("click", function (e) {
      e.preventDefault();
      e.stopPropagation();
      self.next(true);
    });

    this.meta = document.createElement("div");
    this.meta.className = "music-player__meta";
    this.titleEl = document.createElement("div");
    this.titleEl.className = "music-player__title";
    this.statusEl = document.createElement("div");
    this.statusEl.className = "music-player__status";
    this.meta.append(this.titleEl, this.statusEl);

    this.host.append(this.btnPrev, this.btnPlay, this.btnNext, this.meta);
  };

  MusicPlayer.prototype.setTracks = function (list) {
    var self = this;
    this.tracks = new Map();
    (list || []).forEach(function (t) { self.tracks.set(t.id, t); });
    this.bag.setPool((list || []).map(function (t) { return t.id; }));
    this.history = [];
    this.currentId = null;
    this.enabled = (list || []).length > 0;
    this._revokeBlob();
    this._audio.removeAttribute("src");
    this._audio.load();
    this._audio.volume = 1;
    this._audio.muted = false;
    this._paint();
  };

  MusicPlayer.prototype.refresh = async function () {
    try {
      var res = await musicFetch("/music");
      var list = await res.json();
      var withSrc = (list || []).map(function (t) {
        return {
          id: t.id,
          title: t.title || t.fileName || t.id,
          src: t.src || ("/v1/music/file?id=" + encodeURIComponent(t.id))
        };
      });
      this.setTracks(withSrc);
      return withSrc.length;
    } catch (err) {
      this.setTracks([]);
      this._setStatus("нет списка");
      console.warn("[music] refresh failed", err);
      return 0;
    }
  };

  MusicPlayer.prototype.toggle = async function () {
    if (!this.enabled) {
      var n = await this.refresh();
      if (!n) {
        this._setStatus("положите треки в music");
        return;
      }
    }
    if (!this.currentId) {
      await this.next(false);
      return;
    }
    this._audio.muted = false;
    this._audio.volume = 1;
    if (this._audio.paused) {
      try { await this._audio.play(); }
      catch (err) { this._setStatus("play blocked"); console.warn(err); }
    } else {
      this._audio.pause();
    }
    this._paint();
  };

  MusicPlayer.prototype.next = async function (pushHistory) {
    if (!this.enabled) {
      var n = await this.refresh();
      if (!n) {
        this._setStatus("нет треков");
        return;
      }
    }
    if (this._busy) return;
    if (pushHistory && this.currentId) this.history.push(this.currentId);
    var id = this.bag.next();
    if (!id) {
      this._setStatus("очередь пуста");
      return;
    }
    await this._playId(id);
  };

  MusicPlayer.prototype.prev = async function () {
    if (!this.enabled) {
      var n = await this.refresh();
      if (!n) {
        this._setStatus("нет треков");
        return;
      }
    }
    if (this._busy) return;
    if (this.history.length === 0) {
      if (this.currentId && this._audio.currentTime > 2) {
        this._audio.currentTime = 0;
        return;
      }
      this._setStatus("начало очереди");
      return;
    }
    var id = this.history.pop();
    await this._playId(id);
  };

  MusicPlayer.prototype._playId = async function (id) {
    var track = this.tracks.get(id);
    if (!track) return;
    this._busy = true;
    this.currentId = id;
    this._paint();
    this._setStatus("загрузка…");
    try {
      this._audio.muted = false;
      this._audio.volume = 1;
      var response = await fetch(track.src, { headers: authHeaders() });
      if (!response.ok) throw new Error("HTTP " + response.status);
      var blob = await response.blob();
      if (!blob || blob.size === 0) throw new Error("empty audio");
      this._revokeBlob();
      this._blobUrl = URL.createObjectURL(blob);
      this._audio.src = this._blobUrl;
      await this._audio.play();
      this._setStatus(this.bag.remainingInCycle ? (this.bag.remainingInCycle + " в цикле") : "новый круг");
    } catch (err) {
      this._setStatus("не удалось сыграть");
      console.warn("[music] play failed", id, err);
    } finally {
      this._busy = false;
      this._paint();
    }
  };

  MusicPlayer.prototype._revokeBlob = function () {
    if (this._blobUrl) {
      URL.revokeObjectURL(this._blobUrl);
      this._blobUrl = null;
    }
  };

  MusicPlayer.prototype._setStatus = function (text) {
    this.statusEl.textContent = text;
  };

  MusicPlayer.prototype._paint = function () {
    var track = this.currentId ? this.tracks.get(this.currentId) : null;
    this.titleEl.textContent = track && track.title ? track.title : "Музыка";
    var playing = this.enabled && !!this.currentId && !this._audio.paused && !this._audio.ended;
    this.btnPlay.textContent = playing ? "❚❚" : "▶";
    this.btnPlay.classList.toggle("on", playing);
    this.host.classList.toggle("is-idle", !this.enabled);
    this.host.classList.toggle("is-playing", playing);
    if (!this.enabled) this._setStatus("drop-in · music");
    else if (!this.currentId) this._setStatus(this.bag.size + " · shuffle");
    else if (!this.statusEl.textContent || this.statusEl.textContent === "загрузка…") {
      var left = this.bag.remainingInCycle;
      this._setStatus(left ? left + " в цикле" : "новый круг");
    }
  };

  function mountMusicPlayer(host) {
    return new MusicPlayer(host);
  }

  global.WizardMusic = { ShuffleBag: ShuffleBag, MusicPlayer: MusicPlayer, mountMusicPlayer: mountMusicPlayer };
})(window);
