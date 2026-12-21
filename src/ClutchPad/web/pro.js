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
        offerFullScreen();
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

/** A browser only goes full screen after a tap, so the player is asked once, right after pairing. */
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
  $("#clock").textContent = new Date().toLocaleTimeString("en-GB", { hour: "2-digit", minute: "2-digit" });
}
setInterval(tick, 1000);
tick();

function toggleFullScreen() {
  if (document.fullscreenElement) {
    document.exitFullscreen();
  } else {
    document.documentElement.requestFullscreen().catch(() => say("Your browser did not allow full screen"));
  }
}

$("#fullscreen").hidden = isOnHomeScreen || !document.documentElement.requestFullscreen;
$("#fullscreen").onclick = toggleFullScreen;

// ---------- Voice call ----------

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
  const words = `<span class="cut">${name}</span><small>${aboutPerson(person)}</small>`;
  const silent = person.muted || person.mutedByMe;
  const classes = `person ${person.speaking ? "speaking" : ""} ${silent ? "silent" : ""}`;
  if (person.me) {
    return `<div class="${classes}"><div class="name">${words}</div></div>`;
  }
  return `<div class="${classes}">
    <button class="name" data-voice="mutePerson" data-id="${id}" aria-pressed="${person.mutedByMe}"
      aria-label="${person.mutedByMe ? "Unmute" : "Mute"} ${name}">${words}</button>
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
       <button data-voice="leave">Leave</button></div>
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
    <div class="fader" style="--level:${channel.volume}%">
      <span>${name}</span><output>${channel.muted ? "off" : channel.volume}</output>
      <input type="range" min="0" max="100" value="${channel.volume}" data-id="${id}" aria-label="Volume of ${name}">
    </div>
  </div>`;
}

function drawSound() {
  if (dragging) {
    return; // never move a slider under a finger
  }
  const { channels, microphoneMuted: off } = state.sound;
  const microphone = `<button class="mic ${off ? "off" : ""}" data-do="microphone">
    ${icon(off ? "mic-off" : "mic-on")}${off ? "PC mic off" : "PC mic on"}</button>`;
  show($("#sound"), channels.map(drawChannel).join("") + (off == null ? "" : microphone));
}

$("#sound").addEventListener("input", ({ target }) => {
  target.parentElement.style.setProperty("--level", `${target.value}%`);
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
  dragging = target.matches("input");
});
for (const end of ["pointerup", "pointercancel"]) {
  document.addEventListener(end, () => {
    dragging = false;
  });
}

// ---------- Game ----------

function drawGame() {
  const game = state.game;
  const live = game.live;
  const side = live?.team?.toLowerCase() ?? "";
  const out = live && !live.alive && live.status.startsWith("Round ") && !live.tone;
  $("#app").className = [live ? "live" : "idle", out ? "out" : side, live?.tone === "bomb" ? "bomb" : ""].join(" ");
  drawPhoto();
  if (live) {
    drawMatch(game);
  } else {
    drawIdle(game);
  }
  findMoment(game);
}

/** Another picture of the map every 40 seconds. */
function drawPhoto() {
  const pictures = state.game?.art?.pictures ?? [];
  const picture = pictures[Math.floor(Date.now() / 40000) % pictures.length];
  const image = picture ? `url("${art("map", picture)}")` : "";
  const photo = $("#photo");
  if (photo.shown !== image) {
    photo.shown = image;
    photo.style.backgroundImage = image;
  }
}
setInterval(drawPhoto, 5000);

const big = (words, classes = "") => `<b class="big ${classes}">${words}</b>`;
const picture = (id) => (id ? `style="background-image:url(${art("map", id)})"` : "");
const fromAbove = (game) =>
  (game.art?.fromAbove ?? []).map((id) => `<img src="${art("overview", id)}" alt="Map from above">`).join("");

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
  const here = game.here ? `, ${game.here.wins} won and ${game.here.losses} lost here` : "";
  const notes = live.situation?.length
    ? `<span class="notes">${live.situation.map((n) => `<i>${text(n)}</i>`).join("")}</span>`
    : "";
  show($("#where"), `${big(text(live.map))}<span class="cut">${text(live.mode)}${here}</span>${notes}`);

  const side = live.team ? `You are ${live.team}` : "";
  let status = `${big(text(live.status))}${side}`;
  if (live.secondsLeft != null) {
    roundEnds = Date.now() + live.secondsLeft * 1000;
    status = big("", "clock");
  }
  show(
    $("#sum"),
    `<div class="score big" aria-label="${live.us} to ${live.them}"><span>${live.us}</span><span
      class="them">${live.them}</span></div>
     <div class="status">${status}</div>`,
  );
  drawRoundClock();
  show($("#rounds"), drawRounds(live));

  if (live.broadcast) {
    show($("#main"), drawBroadcast(game));
    return;
  }
  const map = fromAbove(game);
  const advice = live.advice
    ? `<div class="advice"><b>${text(live.advice.title)}</b><span class="cut">${text(live.advice.detail)}</span></div>`
    : `<div class="bag">${live.bag.map((id) => `<img src="${art("weapon", id)}" alt="">`).join("")}</div>`;
  show(
    $("#main"),
    `<div class="match"><div class="vitals">
       ${drawHealth(live)}
       ${drawMeter("armor", live.helmet ? "Armor and helmet" : "Armor", live.armor)}
       ${drawWeapon(live)}
       <div class="row money"><span class="label">Money</span>${big(`$${live.money.toLocaleString("en-US")}`)}
         ${advice}</div>
       <div class="cells">
         ${drawCell("Kills", live.kills)}${drawCell("Assists", live.assists)}${drawCell("Deaths", live.deaths)}
         ${live.adr ? drawCell("ADR", live.adr) : drawCell("Headshots", live.headshots ?? "–")}${drawCell("MVP", live.mvps)}
       </div>
     </div>
     ${map ? `<button class="plan" data-overview aria-label="Show the map large">${map}</button>` : ""}</div>`,
  );
}

const drawCell = (label, value) => `<div>${big(value)}<span class="cut">${label}</span></div>`;

/** The words stand on the colour when the bar is long enough to carry them. */
function drawMeter(kind, label, value) {
  const classes = `${value >= 70 ? "full" : ""} ${kind === "health" && value <= 30 ? "low" : ""}`;
  return `<div class="row meter ${kind} ${classes}" style="--level:${value}%">
    <span class="label cut">${label}</span>${big(value)}</div>`;
}

function drawHealth(live) {
  if (live.alive) {
    return drawMeter("health", "Health", live.health);
  }
  return live.watching
    ? drawMeter("health", `Watching ${text(live.watching.name)}`, live.watching.health)
    : drawMeter("health", "Health", 0);
}

function drawWeapon(live) {
  const weapon = live.weapon;
  const image = weapon?.id ? `<img src="${art("weapon", weapon.id)}" alt="">` : "";
  const ammo = weapon?.clip == null ? "" : big(`${weapon.clip}/${weapon.reserve}`);
  const skin = weapon?.skin ? ` <em>${text(weapon.skin)}</em>` : "";
  return `<div class="row weapon">${image}<span class="label cut">${text(weapon?.name ?? "No weapon")}${skin}</span>${ammo}</div>`;
}

function drawRoundClock() {
  const clock = $(".status .clock");
  if (clock) {
    const seconds = Math.max(0, Math.ceil((roundEnds - Date.now()) / 1000));
    clock.textContent = `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")}`;
    clock.classList.toggle("late", seconds <= 10);
  }
}
setInterval(drawRoundClock, 200);

function drawIdle(game) {
  let words = ["CS2 is closed", ""];
  if (game.receiving) {
    words = ["Ready", "The next match shows here by itself"];
  } else if (game.running) {
    words = ["CS2 is open", "No match data yet. If this stays, restart CS2 once."];
  }
  show($("#where"), `${big(words[0])}<span class="cut">${words[1]}</span>`);
  show($("#rounds"), "");

  const all = game.overall;
  const start = game.running ? "" : `<button class="start" data-do="startGame">Start CS2</button>`;
  show($("#sum"), all ? drawFacts(all, start) : `<div class="facts"><div>${big("No matches yet")}</div></div>${start}`);

  const { premier, other } = game.maps;
  const first = premier.length ? premier : other;
  const hint = `<p class="empty">Your win rate, kills per death and maps fill in after your first Competitive, Premier or
    Wingman match.</p>`;
  const others = other.map((m) => `<span><b>${text(m.name)}</b> ${m.wins}–${m.losses}</span>`).join("");
  const trainer = game.callouts?.length ? `<button class="action" data-trainer>Learn callouts</button>` : "";
  show(
    $("#main"),
    `<div class="pool">
      ${drawSteam()}
      <div class="title"><h2>${premier.length ? "Premier maps this season" : "Your maps"}</h2>${trainer}</div>
      ${all ? "" : hint}
      <div class="strips">${first.map(drawStrip).join("")}</div>
      ${premier.length && other.length ? `<div class="others"><span>Other maps</span>${others}</div>` : ""}
      ${game.evening ? drawEvening(game.evening) : ""}
    </div>`,
  );
}

function drawFacts(all, start) {
  const fact = (value, label, classes = "") => `<div class="${classes}">${big(value)}${label}</div>`;
  const last = all.recent.length;
  const streak = Math.abs(all.streak);
  const run = streak < 2 ? "" : `, ${streak} ${all.streak > 0 ? "wins" : "losses"} in a row`;
  const result = (r) => (r > 0 ? `<i class="won">W</i>` : r < 0 ? `<i>L</i>` : `<i>D</i>`);
  return `<div class="facts">
      ${fact(`${all.winRate}%`, `won of ${count(all.count, "match").replace("matchs", "matches")}`, "first")}
      ${fact(all.killsPerDeath, "kills per death")}
      ${fact(all.headshots ?? "–", "headshots")}
      ${all.adr ? fact(all.adr, "damage a round") : fact(all.killsPerMatch, "kills a match")}
    </div>
    ${
      start ||
      `<div class="form">${last === 1 ? "Last match" : `Last ${last}`}${run}
      <div>${all.recent.map(result).join("")}</div></div>`
    }`;
}

function drawStrip(map) {
  const record = map.played
    ? `<span class="record">${map.wins}–${map.losses}</span><span>${map.killsPerDeath} K/D${map.adr ? `, ${map.adr} ADR` : ""}</span>`
    : `<span>Not played</span>`;
  return `<div class="strip ${map.played ? "" : "new"}" ${picture(map.id)}>${big(text(map.name))}${record}</div>`;
}

function drawEvening(evening) {
  const matches = evening.matches.map((m) => {
    const tag = m.card ? `button data-card="${text(m.card)}" aria-label="Share this match"` : "div";
    return `<${tag} class="${m.us > m.them ? "won" : m.us < m.them ? "lost" : ""}">
      ${big(`${m.us}:${m.them}`)}<span class="cut">${text(m.map)}</span>
      <small>${m.kills} / ${m.assists} / ${m.deaths}</small></${tag.split(" ")[0]}>`;
  });
  return `<div class="today" aria-label="Today">${matches.join("")}</div>`;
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
    showMoment(
      "mvp",
      `<div class="words">${big("MVP")}<p>${live.mvps === 1 ? "Your first this match" : `${live.mvps} this match`}</p></div>`,
      3500,
    );
  }
}

function showResult(game) {
  const live = game.live;
  const title = { win: "Victory", loss: "Defeat", draw: "Draw" }[live.result];
  const numbers = [count(live.kills, "kill"), count(live.assists, "assist"), count(live.deaths, "death")];
  if (live.mvps) {
    numbers.push(count(live.mvps, "MVP"));
  }
  showMoment(
    live.result,
    `<div class="picture" ${picture(game.art?.pictures[0])}></div>
     ${live.result === "win" ? drawConfetti() : ""}
     <div class="words">${big(title)}
       <p>${big(`${live.us}:${live.them}`)}${text(live.map)}. ${numbers.join(", ")}</p></div>`,
    8000,
  );
}

function drawConfetti() {
  const colors = ["#101214", "#eef1f0", "#ff5039"];
  const random = (from, to) => (from + Math.random() * (to - from)).toFixed(2);
  return Array.from(
    { length: 70 },
    (_, i) => `<i class="confetti" style="left:${random(0, 100)}%;background:${colors[i % 3]};
      --drift:${random(-9, 9)}vw;--turn:${random(300, 1200)}deg;
      animation-duration:${random(2.5, 5)}s;animation-delay:${random(0, 2)}s"></i>`,
  ).join("");
}

function showMoment(kind, html, milliseconds) {
  clearTimeout(momentTimer);
  $("#moment").innerHTML = html;
  $("#moment").className = `on ${kind} ${state.game.live.team?.toLowerCase() ?? ""}`;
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
