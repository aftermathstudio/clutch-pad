"use strict";

const $ = (selector) => document.querySelector(selector);

/** The latest of everything the PC has sent: game, voice and sound. */
const state = {};

// ---------- Small helpers ----------

const escapes = { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" };
const text = (value) => String(value ?? "").replace(/[&<>"']/g, (c) => escapes[c]);
const icon = (name) => `<svg aria-hidden="true"><use href="#${name}"/></svg>`;
const art = (kind, name) => `/art/${kind}/${encodeURIComponent(name)}`;
const count = (number, word) => `${number} ${word}${number === 1 ? "" : "s"}`;

/** Only touches the page when something is different, so taps and animations are never cut off. */
function show(element, html) {
  if (element.shown !== html) {
    element.shown = html;
    element.innerHTML = html;
  }
}

function send(message) {
  if (socket?.readyState === WebSocket.OPEN) {
    socket.send(JSON.stringify(message));
  }
}

let noteTimer;
function say(words) {
  $("#note").textContent = words;
  $("#note").classList.add("on");
  clearTimeout(noteTimer);
  noteTimer = setTimeout(() => $("#note").classList.remove("on"), 2500);
}

// ---------- Connection ----------

const NOT_PAIRED = 4401;
let socket;
let retryTimer;
let lastHeard = 0;
let pageVersion;

const isPairing = () => document.body.classList.contains("pairing");

function connect() {
  clearTimeout(retryTimer);
  const mine = new WebSocket(`ws://${location.host}/live`);
  socket = mine;
  lastHeard = Date.now();
  mine.onmessage = (event) => {
    if (mine === socket) {
      lastHeard = Date.now();
      document.body.classList.remove("offline");
      if ($("#android").hidden) {
        document.body.classList.remove("pairing");
      }
      receive(JSON.parse(event.data));
    }
  };
  mine.onclose = (event) => {
    if (mine !== socket) {
      return;
    }
    document.body.classList.add("offline");
    if (event.code === NOT_PAIRED) {
      startPairing();
    } else {
      retryTimer = setTimeout(connect, 1500);
    }
  };
}

function receive(message) {
  if (message.version) {
    // After an update of the app on the PC, the tablet loads the new page by itself.
    if (pageVersion && pageVersion !== message.version) {
      location.reload();
      return;
    }
    pageVersion = message.version;
  }
  if (message.say) {
    say(message.say);
  }
  if (message.game) {
    state.game = message.game;
    drawGame();
    drawAsk(message.game);
    drawExtras(message.game);
  }
  if (message.steam) {
    state.steam = message.steam;
    if (state.game) {
      drawGame();
    }
  }
  if (message.voice) {
    state.voice = message.voice;
    drawVoice();
  }
  if (message.sound) {
    state.sound = message.sound;
    drawSound();
  }
}

/** Wi-Fi can drop without a word, so the PC is asked every few seconds whether it is still there. */
setInterval(() => {
  if (isPairing() || document.hidden) {
    return;
  }
  send({ do: "ping" });
  if (Date.now() - lastHeard > 9000) {
    socket.close();
    connect();
  }
}, 3000);

document.addEventListener("visibilitychange", () => {
  const broken = socket.readyState > WebSocket.OPEN || Date.now() - lastHeard > 8000;
  if (!document.hidden && !isPairing() && broken) {
    connect();
  }
});

// ---------- Pairing ----------

const isApple =
  /iPad|iPhone/.test(navigator.userAgent) || (/Mac/.test(navigator.userAgent) && navigator.maxTouchPoints > 1);
const isOnHomeScreen = navigator.standalone === true;
const isAndroid = /Android/.test(navigator.userAgent);
let codeInLink = new URLSearchParams(location.search).get("c");
let stayInBrowser = !isApple || isOnHomeScreen;

function startPairing() {
  document.body.classList.add("pairing");
  // On Apple devices an app on the Home Screen does not share its pairing with Safari.
  // So the code in the link is kept for the app, unless the player wants to stay in Safari.
  $("#install").hidden = stayInBrowser;
  $("#enter").hidden = !stayInBrowser;
  $("#android").hidden = true;
  if (stayInBrowser && codeInLink) {
    pair(codeInLink);
    codeInLink = null; // it works only once
  }
}

async function pair(code) {
  const problem = $("#problem");
  problem.textContent = "";
  try {
    const answer = await fetch("/pair", { method: "POST", headers: { "X-Clutch-Pad": "1" }, body: code });
    if (answer.ok) {
      connect();
      if (isAndroid && !$("#fullscreen").hidden) {
        offerFullScreen(); // a browser only goes full screen after a tap
      }
    } else if (answer.status === 401) {
      problem.textContent = "That is not the right code.";
    } else {
      problem.textContent = "This code has ended. Choose New code in the Clutch Pad window on your PC.";
    }
  } catch {
    problem.textContent = "Your PC did not answer. Are both on the same network?";
  }
  $("#code").value = "";
}

function offerFullScreen() {
  $("#enter").hidden = true;
  $("#android").hidden = false;
}

function closeOffer() {
  $("#android").hidden = true;
  document.body.classList.remove("pairing");
}

$("#later").onclick = closeOffer;
$("#fill").onclick = () => {
  closeOffer();
  toggleFullScreen();
};

$("#stay").onclick = () => {
  stayInBrowser = true;
  startPairing();
};

$("#code").oninput = (event) => {
  if (/^\d{6}$/.test(event.target.value)) {
    pair(event.target.value);
  }
};

// ---------- Clock and full screen ----------

function tick() {
  const now = new Date();
  $("#clock").textContent = now.toLocaleTimeString("en-GB", { hour: "2-digit", minute: "2-digit" });
  $("#date").textContent = now.toLocaleDateString("en-GB", { weekday: "long", day: "numeric", month: "long" });
}
setInterval(tick, 1000);
tick();

$("#fullscreen").hidden = isOnHomeScreen || !document.documentElement.requestFullscreen;
function toggleFullScreen() {
  if (document.fullscreenElement) {
    document.exitFullscreen();
  } else {
    document.documentElement.requestFullscreen().catch(() => {});
  }
}
$("#fullscreen").onclick = toggleFullScreen;

// ---------- Voice call ----------

const faceColors = ["#4f74c9", "#8a5bb5", "#2f8577", "#b0603c", "#a84670", "#5d7f3a"];
const faceColor = (id) => faceColors[[...id].reduce((sum, c) => sum + c.charCodeAt(0), 0) % faceColors.length];

function aboutPerson(person) {
  if (person.mutedByMe) {
    return "Muted by you";
  }
  if (person.deafened) {
    return "Deafened";
  }
  if (person.muted) {
    return "Muted";
  }
  return person.me ? "You" : `${person.volume}%`;
}

function drawPerson(person) {
  const id = text(person.id);
  const name = text(person.name);
  const letter = text([...person.name][0]?.toUpperCase());
  const color = `style="background:${faceColor(person.id)}"`;
  const silent = person.muted || person.mutedByMe;
  const words = `<div class="name"><span class="cut">${name}</span><small>${aboutPerson(person)}</small></div>`;
  const classes = `person ${person.speaking ? "speaking" : ""} ${silent ? "silent" : ""}`;
  if (person.me) {
    return `<div class="${classes}"><span class="face" ${color}>${letter}</span>${words}</div>`;
  }
  return `<div class="${classes}">
    <button class="face" ${color} data-voice="mutePerson" data-id="${id}"
      aria-label="${person.mutedByMe ? "Unmute" : "Mute"} ${name}">${letter}</button>
    ${words}
    <button class="step" data-voice="volume" data-step="-10" data-id="${id}" aria-label="${name} quieter">−</button>
    <button class="step" data-voice="volume" data-step="10" data-id="${id}" aria-label="${name} louder">+</button>
  </div>`;
}

function drawVoice() {
  const voice = state.voice;
  const panel = $("#voice");
  const title = (words) => `<div class="title"><h2 class="cut">${words}</h2></div>`;
  if (!voice.setUp) {
    show(
      panel,
      `${title("Discord")}<p>See who is talking, set the volume of each friend and mute yourself here.
       To start, connect Discord in the Clutch Pad window on your PC.</p>`,
    );
    return;
  }
  if (!voice.ready) {
    show(
      panel,
      `${title("Discord")}<p>Discord is not open on your PC.</p>
       <button class="wide" data-do="openDiscord">Open Discord</button>`,
    );
    return;
  }

  const buttons = `<div class="two">
    <button class="wide ${voice.muted ? "off" : ""}" data-voice="mute">
      ${icon(voice.muted ? "mic-off" : "mic-on")}${voice.muted ? "Muted" : "Mute"}</button>
    <button class="wide ${voice.deafened ? "off" : ""}" data-voice="deafen">
      ${icon(voice.deafened ? "ears-off" : "ears-on")}${voice.deafened ? "Deafened" : "Deafen"}</button>
  </div>`;
  if (!voice.channel) {
    const join = `<button class="wide" data-voice="join">Join ${text(voice.lastChannel)}</button>`;
    show(
      panel,
      `${title("Discord")}<p>You are not in a voice channel.</p><div class="people"></div>
       ${voice.lastChannel ? join : ""}${buttons}`,
    );
    return;
  }

  const scrolled = panel.querySelector(".people")?.scrollTop ?? 0;
  show(
    panel,
    `<div class="title"><h2 class="cut">${text(voice.channel)}</h2>
       <button class="quiet" data-voice="leave">Leave</button></div>
     <div class="people">${voice.people.map(drawPerson).join("")}</div>${buttons}`,
  );
  panel.querySelector(".people").scrollTop = scrolled;
}

// ---------- Sound ----------

let dragging = false;
let lastVolume = 0;

function drawChannel(channel) {
  const id = text(channel.id);
  const name = text(channel.name);
  return `<div class="channel ${channel.muted ? "muted" : ""}">
    <button data-do="mute" data-id="${id}" aria-label="${channel.muted ? "Unmute" : "Mute"} ${name}">
      ${icon(channel.muted ? "sound-off" : "sound-on")}</button>
    <span>${name}</span>
    <input class="slider" type="range" min="0" max="100" value="${channel.volume}" data-id="${id}"
      style="--level:${channel.volume}%" aria-label="Volume of ${name}">
    <output>${channel.muted ? "off" : channel.volume}</output>
  </div>`;
}

function drawSound() {
  if (dragging) {
    return; // never move a slider under a finger
  }
  const { channels, microphoneMuted: off } = state.sound;
  const microphone = `<button class="wide ${off ? "off" : ""}" data-do="microphone">
    ${icon(off ? "mic-off" : "mic-on")}${off ? "Windows mic is off" : "Windows mic is on"}</button>`;
  show($("#sound"), channels.map(drawChannel).join("") + (off == null ? "" : microphone));
}

$("#sound").addEventListener("input", ({ target }) => {
  target.style.setProperty("--level", `${target.value}%`);
  target.parentElement.querySelector("output").textContent = target.value;
  if (Date.now() - lastVolume > 60) {
    lastVolume = Date.now();
    send({ do: "volume", id: target.dataset.id, value: Number(target.value) });
  }
});
$("#sound").addEventListener("change", ({ target }) => {
  send({ do: "volume", id: target.dataset.id, value: Number(target.value) });
});
$("#sound").addEventListener("pointerdown", ({ target }) => {
  dragging = target.matches(".slider");
});
for (const end of ["pointerup", "pointercancel"]) {
  document.addEventListener(end, () => {
    dragging = false;
  });
}

// ---------- Game ----------

function drawGame() {
  const game = state.game;
  drawBackdrop();
  if (game.live) {
    drawMatch(game);
  } else {
    drawIdle(game);
  }
  findMoment(game);
}

/** Another picture of the map every 40 seconds. */
function drawBackdrop() {
  const pictures = state.game?.art?.pictures ?? [];
  const picture = pictures[Math.floor(Date.now() / 40000) % pictures.length];
  const image = picture ? `url("${art("map", picture)}")` : "";
  const backdrop = $("#backdrop");
  if (backdrop.shown !== image) {
    backdrop.shown = image;
    backdrop.style.backgroundImage = image;
  }
}
setInterval(drawBackdrop, 5000);

const badge = (game) => (game.art?.badge ? `<img src="${art("badge", game.art.badge)}" alt="">` : "");

const fromAbove = (game) =>
  (game.art?.fromAbove ?? []).map((id) => `<img src="${art("overview", id)}" alt="Map from above">`).join("");

function box(label, value, bar) {
  const line = bar == null ? "" : `<div class="bar" style="width:${bar}%"></div>`;
  return `<div class="box"><span class="cut">${label}</span><strong>${value ?? "–"}</strong>${line}</div>`;
}

const roundsIn = { Wingman: 16, Casual: 15 };
let roundEnds = 0;

function drawRounds(live) {
  if (!live.roundWins.length) {
    return "";
  }
  const length = roundsIn[live.mode] ?? 24;
  const rounds = Array.from({ length: Math.max(length, live.roundWins.length) }, (_, i) => {
    const half = i === Math.floor(length / 2) ? "half" : "";
    return `<i class="${live.roundWins[i] ?? ""} ${half}"></i>`;
  });
  return `<div class="rounds">${rounds.join("")}</div>`;
}

function drawMatch(game) {
  const live = game.live;
  const other = live.team === "T" ? "CT" : "T";
  const side = live.team ? `You are ${live.team}` : "";
  const here = game.here ? `<small>${game.here.wins} won, ${game.here.losses} lost here</small>` : "";
  let status = `<b>${text(live.status)}</b><small>${side}</small>`;
  if (live.secondsLeft != null) {
    roundEnds = Date.now() + live.secondsLeft * 1000;
    status = `<b class="time"></b><small>${text(live.status)}. ${side}</small>`;
  }
  show(
    $("#hero"),
    `<button class="hero ${live.tone ?? ""}" data-overview aria-label="Show the map from above">
      <div class="top">
        <div class="where">${badge(game)}<div>
          <b class="cut">${text(live.map)}</b><small>${text(live.mode)}</small>${here}${drawSituation(live)}</div></div>
        <div class="score"><span class="${live.team ?? ""}">${live.us}</span><i>:</i><span
          class="${live.team ? other : ""}">${live.them}</span></div>
        <div class="status">${status}</div>
      </div>
      ${drawRounds(live)}
    </button>`,
  );
  drawRoundClock();

  if (live.broadcast) {
    show($("#details"), drawBroadcast(game));
    return;
  }
  const map = fromAbove(game);
  show(
    $("#details"),
    `${drawAdvice(live)}<div class="boxes">
      ${drawHealth(live)}
      ${box(live.helmet ? "Armor, helmet" : "Armor", live.armor, live.armor)}
      ${box("Money", `$${live.money.toLocaleString("en-US")}`)}
      ${box("Kills, assists, deaths", `${live.kills} / ${live.assists} / ${live.deaths}`)}
      ${drawWeapon(live)}
      ${live.adr ? box("Damage a round", live.roundDamage ? `${live.adr}<small>+${live.roundDamage}</small>` : live.adr) : box("Kills a round", live.killsPerRound)}
      ${box("Headshots, MVPs", `${live.headshots ?? "–"} / ${live.mvps}`)}
    </div>
    ${map ? `<div class="radar">${map}</div>` : ""}`,
  );
}

const drawSituation = (live) =>
  live.situation?.length ? `<span class="notes">${live.situation.map((n) => `<i>${text(n)}</i>`).join("")}</span>` : "";

/** A buy tip during buy time, from your money and your team's losses. */
const drawAdvice = (live) =>
  live.advice
    ? `<div class="advice"><span>Buy tip</span><b>${text(live.advice.title)}</b><small>${text(live.advice.detail)}</small></div>`
    : "";

function drawHealth(live) {
  if (live.alive) {
    return box("Health", live.health, live.health);
  }
  return live.watching
    ? box(`Watching ${text(live.watching.name)}`, live.watching.health, live.watching.health)
    : box("Health", "–");
}

function drawWeapon(live) {
  const weapon = live.weapon;
  const picture = weapon?.id ? `<img src="${art("weapon", weapon.id)}" alt="">` : "";
  const ammo = weapon?.clip == null ? "–" : `${weapon.clip} / ${weapon.reserve}`;
  const bag = live.bag.map((id) => `<img src="${art("weapon", id)}" alt="">`).join("");
  return `<div class="box double weapon">${picture}
    <div class="name"><span class="cut">${text(weapon?.name ?? "No weapon")}</span><strong>${ammo}</strong>${weapon?.skin ? `<em class="cut">${text(weapon.skin)}</em>` : ""}</div>
    <div class="bag">${bag}</div></div>`;
}

function drawRoundClock() {
  const clock = $(".hero .time");
  if (clock) {
    const seconds = Math.max(0, Math.ceil((roundEnds - Date.now()) / 1000));
    clock.textContent = `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")}`;
    clock.classList.toggle("late", seconds <= 10);
  }
}
setInterval(drawRoundClock, 200);

function drawIdle(game) {
  let words = ["CS2 is closed", "Start it here or on your PC."];
  if (game.receiving) {
    words = ["Ready for the next match", "It shows here by itself when the map loads."];
  } else if (game.running) {
    words = ["CS2 is open", "No match data yet. If this stays, restart CS2 once."];
  }
  const start = `<button data-do="startGame">Start CS2</button>`;
  show(
    $("#hero"),
    `<div class="hero idle"><div class="top">
      <div class="where">${badge(game)}<div><b>${words[0]}</b><small>${words[1]}</small></div></div>
      ${game.running ? "" : start}
    </div></div>`,
  );
  const trainer = game.callouts?.length ? `<button class="wide trainer" data-trainer>Learn callouts</button>` : "";
  show($("#details"), drawSteam() + (game.overall ? drawOverall(game) : drawNoMatches()) + trainer);
}

const drawNoMatches = () =>
  `<div class="box tall"><strong>No matches yet</strong><span>Your win rate, kills per death and maps fill in
    after your first Competitive, Premier or Wingman match.</span></div>`;

function drawOverall(game) {
  const all = game.overall;
  const result = (r) => (r > 0 ? `<i class="won">W</i>` : r < 0 ? `<i class="lost">L</i>` : `<i>D</i>`);
  const last = all.recent.length;
  return `<div class="boxes">
      ${box("Matches", all.count)}
      ${box("Won", `${all.winRate}%`, all.winRate)}
      ${box("Kills per death", all.killsPerDeath)}
      ${box("Headshots", all.headshots)}
      <div class="box double"><span>${last === 1 ? "Last match" : `Last ${last} matches`}</span>
        <div class="recent">${all.recent.map(result).join("")}</div></div>
      ${all.adr ? box("Damage a round", all.adr) : box("Kills a match, best", `${all.killsPerMatch} / ${all.mostKills}`)}
      ${box("Best round", all.aces ? `ACE${all.aces > 1 ? ` ×${all.aces}` : ""}` : all.bestRound ? `${all.bestRound} kills` : null)}
      ${all.streak < 0 ? box("Losses in a row", -all.streak) : box("Wins in a row", all.streak)}
    </div>
    ${drawMaps(game.maps)}
    ${game.evening ? drawEvening(game.evening) : ""}`;
}

/** This season's Premier maps, played or not, then the other maps that were played. */
function drawMaps({ premier, other }) {
  const group = (title, maps) =>
    maps.length ? `<h2>${title}</h2><div class="boxes">${maps.map(drawMapTile).join("")}</div>` : "";
  return premier.length
    ? group("Premier maps this season", premier) + group("Other maps", other)
    : group("Maps", other);
}

function drawMapTile(map) {
  const picture = map.id ? `background-image:url(${art("map", map.id)})` : "";
  const played = map.wins + map.losses;
  const share = played ? `<div class="share" style="--won:${(100 * map.wins) / played}%"></div>` : "";
  const damage = map.adr ? `, ${map.adr} ADR` : "";
  const record = map.played
    ? `${map.wins} won, ${map.losses} lost, ${map.killsPerDeath} K/D${damage}`
    : "Not played yet";
  return `<div class="tile ${map.played ? "" : "new"}" style="${picture}"><b>${text(map.name)}</b>
    <small>${record}</small>${share}</div>`;
}

function drawEvening(evening) {
  const matches = evening.matches.map((m) => {
    const tag = m.card ? `button data-card="${text(m.card)}" aria-label="Share this match"` : "div";
    return `<${tag} class="card ${m.us > m.them ? "won" : m.us < m.them ? "lost" : ""}">
      <b>${m.us}:${m.them}</b><span class="cut">${text(m.map)}</span>
      <small>${m.kills} / ${m.assists} / ${m.deaths}${m.adr ? `, ${m.adr} ADR` : ""}</small></${tag.split(" ")[0]}>`;
  });
  return `<h2>Today: ${evening.wins} won, ${evening.losses} lost, ${evening.killsPerDeath} kills per death</h2>
    <div class="evening">${matches.join("")}</div>`;
}

// ---------- Moments: a win, a loss and an MVP ----------

let before = null;
let momentTimer;

function findMoment(game) {
  const live = game.live;
  const earlier = before;
  before = live && { map: live.map, result: live.result, mvps: live.mvps };
  if (!live || earlier?.map !== live.map) {
    return; // the tablet has just joined, so nothing has happened yet
  }
  if (live.result && !earlier.result) {
    showResult(game);
  } else if (live.mvps > earlier.mvps && !live.result) {
    showMoment("mvp", `<div class="words">${icon("star")}<h1>MVP</h1><p>${live.mvps} this match</p></div>`, 3500);
  }
}

function showResult(game) {
  const live = game.live;
  const title = { win: "Victory", loss: "Defeat", draw: "Draw" }[live.result];
  const picture = game.art?.pictures[0];
  const numbers = [count(live.kills, "kill"), count(live.assists, "assist"), count(live.deaths, "death")];
  if (live.mvps) {
    numbers.push(count(live.mvps, "MVP"));
  }
  showMoment(
    live.result,
    `<div class="picture" ${picture ? `style="background-image:url(${art("map", picture)})"` : ""}></div>
     ${live.result === "win" ? drawConfetti() : ""}
     <div class="words">${badge(game)}<h1>${title}</h1><strong>${live.us} : ${live.them}</strong>
       <p>${text(live.map)}. ${numbers.join(", ")}</p></div>`,
    8000,
  );
}

function drawConfetti() {
  const colors = ["#4bd48a", "#7db2ff", "#f2c45e", "#ffffff"];
  const random = (from, to) => (from + Math.random() * (to - from)).toFixed(2);
  return Array.from(
    { length: 70 },
    (_, i) => `<i class="confetti" style="left:${random(0, 100)}%;background:${colors[i % 4]};
      --drift:${random(-9, 9)}vw;--turn:${random(300, 1200)}deg;
      animation-duration:${random(2.5, 5)}s;animation-delay:${random(0, 2)}s"></i>`,
  ).join("");
}

function showMoment(kind, html, milliseconds) {
  clearTimeout(momentTimer);
  $("#moment").innerHTML = html;
  $("#moment").className = `on ${kind}`;
  momentTimer = setTimeout(endMoment, milliseconds);
}

function endMoment() {
  clearTimeout(momentTimer);
  $("#moment").classList.add("leaving");
  momentTimer = setTimeout(() => {
    $("#moment").className = "";
    $("#moment").innerHTML = "";
  }, 400);
}

// ---------- Taps ----------

$("#moment").onclick = endMoment;
$("#overview").onclick = () => $("#overview").classList.remove("on");

document.addEventListener("click", (event) => {
  const button = event.target.closest("button");
  if (!button) {
    return;
  }
  const { voice, do: action, id, step, overview } = button.dataset;
  if (voice) {
    send({ do: "voice", action: voice, id, step: Number(step ?? 0) });
  } else if (action) {
    send({ do: action, id });
  } else if (overview != null && fromAbove(state.game)) {
    $("#overview").innerHTML = fromAbove(state.game);
    $("#overview").classList.add("on");
  }
});

document.addEventListener("contextmenu", (event) => event.preventDefault());

connect();

// ---------- A friendly ask for a coffee, after a finished match and never during one ----------

const COFFEE = "https://buymeacoffee.com/";

function drawAsk(game) {
  const page = game.support;
  const show = Boolean(page?.startsWith(COFFEE)) && !game.live;
  if (show) {
    $("#coffee").href = page;
  }
  $("#ask").hidden = !show;
}

function answerAsk(answer) {
  $("#ask").hidden = true;
  send({ do: "support", answer });
}

$("#coffee").onclick = () => answerAsk("yes"); // the link itself opens the page in the browser
$("#notnow").onclick = () => answerAsk("no");
