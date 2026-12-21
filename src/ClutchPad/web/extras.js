"use strict";

// Shared by both looks, after app.js or pro.js: the match found alert, the screen effects, multi-kills, the
// picture of a match to share, the callout trainer, watching mode and the news of CS2. Each look styles them.

const isPro = typeof big === "function";
const huge = (words) => (isPro ? big(words) : `<h1>${words}</h1>`);

/** Called by the look with every new state of the game. */
function drawExtras(game) {
  if (game.live?.broadcast) {
    requestAnimationFrame(fitPlans);
  }
  drawFound(game.matchFound);
  drawEffects(game.live?.alive ? game.live.effects : null);
  findMultiKill(game);
  offerCard(game);
}

/** Pictures from above keep their shape: each fills its box as far as it can. */
function fitPlans() {
  for (const plan of document.querySelectorAll(".plan-box > .plan")) {
    const img = plan.querySelector("img");
    if (!img.naturalWidth) {
      img.onload = fitPlans;
      continue;
    }
    const box = plan.parentElement;
    const ratio = img.naturalWidth / img.naturalHeight;
    const width = Math.min(box.clientWidth, box.clientHeight * ratio);
    plan.style.width = `${Math.floor(width)}px`;
    plan.style.height = `${Math.floor(width / ratio)}px`;
  }
}
window.addEventListener("resize", fitPlans);

// ---------- Match found: a sound and a big sign, so you can leave the PC while you queue ----------

let audio;
let foundEnds = 0;
let beepTimer;

// A browser only plays sound after a tap, so the first tap anywhere prepares it.
document.addEventListener(
  "pointerdown",
  () => {
    audio ??= new (window.AudioContext || window.webkitAudioContext)();
    audio.resume?.();
  },
  { capture: true },
);

function beep() {
  if (!audio || audio.state !== "running") {
    return;
  }
  for (const [at, pitch] of [
    [0, 880],
    [0.18, 1175],
    [0.36, 1568],
  ]) {
    const tone = audio.createOscillator();
    const volume = audio.createGain();
    tone.frequency.value = pitch;
    volume.gain.setValueAtTime(0.0001, audio.currentTime + at);
    volume.gain.exponentialRampToValueAtTime(0.4, audio.currentTime + at + 0.02);
    volume.gain.exponentialRampToValueAtTime(0.0001, audio.currentTime + at + 0.16);
    tone.connect(volume).connect(audio.destination);
    tone.start(audio.currentTime + at);
    tone.stop(audio.currentTime + at + 0.18);
  }
  navigator.vibrate?.([200, 100, 200]);
}

function drawFound(secondsLeft) {
  const found = $("#found");
  if (secondsLeft == null) {
    closeFound();
    return;
  }
  foundEnds = Date.now() + secondsLeft * 1000;
  if (found.hidden) {
    found.hidden = false;
    beep();
    clearInterval(beepTimer);
    beepTimer = setInterval(beep, 3000);
    tickFound();
  }
}

function tickFound() {
  const found = $("#found");
  if (found.hidden) {
    return;
  }
  const left = Math.ceil((foundEnds - Date.now()) / 1000);
  if (left <= 0) {
    closeFound();
    return;
  }
  found.querySelector(".left").textContent = `${left} s`;
}
setInterval(tickFound, 250);

function closeFound() {
  $("#found").hidden = true;
  clearInterval(beepTimer);
}
$("#found").onclick = closeFound;

// ---------- Flashed, in a smoke, burning: the tablet shows what the screen shows ----------

function drawEffects(effects) {
  const layer = $("#effects");
  const flashed = effects?.flashed ?? 0;
  const smoked = effects?.smoked ?? 0;
  const burning = effects?.burning ?? 0;
  layer.style.setProperty("--flashed", (flashed * 0.9).toFixed(2));
  layer.style.setProperty("--smoked", (smoked * 0.55).toFixed(2));
  layer.style.setProperty("--burning", burning.toFixed(2));
}

// ---------- Three, four or five kills in one round ----------

let killsSeen = { round: null, kills: 0 };

function findMultiKill(game) {
  const live = game.live;
  if (!live || live.broadcast) {
    killsSeen = { round: null, kills: 0 };
    return;
  }
  const round = `${live.map}:${live.us + live.them}`;
  const before = killsSeen;
  killsSeen = { round, kills: live.roundKills };
  if (before.round !== round || live.roundKills <= before.kills || live.roundKills < 3) {
    return; // a new round, or the tablet has just joined
  }
  const title = { 3: "3K", 4: "4K" }[live.roundKills] ?? "ACE";
  const words = { 3: "Three in one round", 4: "Four in one round" }[live.roundKills] ?? "The whole team, alone";
  showMoment("multi", `<div class="words">${huge(title)}<p>${words}</p></div>`, 3500);
}

// ---------- The picture of a match, to save or share ----------

function offerCard(game) {
  const moment = $("#moment");
  const card = game.evening?.matches?.[0]?.card;
  const isResult = ["win", "loss", "draw"].some((kind) => moment.classList.contains(kind));
  if (card && isResult && moment.classList.contains("on") && !moment.querySelector("[data-card]")) {
    moment
      .querySelector(".words")
      ?.insertAdjacentHTML("beforeend", `<button class="share" data-card="${text(card)}">Share this match</button>`);
  }
}

function openCard(name) {
  const box = $("#card");
  box.innerHTML = `<div class="frame">
      <img src="/card/${encodeURIComponent(name)}" alt="Picture of the match">
      <p>Touch and hold the picture to save or share it. Your PC keeps a copy in Pictures, Clutch Pad.</p>
      <button class="close">Close</button>
    </div>`;
  // Long press must reach the picture, so the page's block on the menu stops here.
  box.querySelector("img").addEventListener("contextmenu", (event) => event.stopPropagation());
  box.hidden = false;
}

$("#card").addEventListener("click", (event) => {
  if (event.target.matches(".close") || event.target === $("#card")) {
    $("#card").hidden = true;
  }
});

// ---------- Callout trainer: learn the names of the areas, then test yourself ----------

const trainer = { map: null, data: null, level: false, mode: "learn", asked: null, right: 0, total: 0, answer: null };
const QUESTIONS = 10;

async function openTrainer(map) {
  const maps = state.game?.callouts ?? [];
  map ??= trainer.map && maps.some((m) => m.id === trainer.map) ? trainer.map : maps[0]?.id;
  if (!map) {
    return;
  }
  $("#trainer").hidden = false;
  if (trainer.map !== map || !trainer.data) {
    trainer.map = map;
    trainer.level = false;
    trainer.data = null;
    drawTrainer();
    const answer = await fetch(`/places/${encodeURIComponent(map)}`);
    trainer.data = answer.ok ? await answer.json() : { places: [] };
  }
  startMode(trainer.mode);
}

function startMode(mode) {
  Object.assign(trainer, { mode, right: 0, total: 0, answer: null, asked: null });
  if (mode === "quiz") {
    ask();
  }
  drawTrainer();
}

const placesHere = () => (trainer.data?.places ?? []).filter((p) => p.lower === trainer.level);

function ask() {
  const places = placesHere();
  const choices = places.filter((p) => p.name !== trainer.asked?.name);
  trainer.asked = choices[Math.floor(Math.random() * choices.length)] ?? null;
  trainer.answer = null;
}

function drawTrainer() {
  const box = $("#trainer");
  const maps = state.game?.callouts ?? [];
  const data = trainer.data;
  const chips = maps
    .map(
      (m) =>
        `<button class="chip ${m.id === trainer.map ? "on" : ""}" data-place-map="${text(m.id)}">${text(m.name)}</button>`,
    )
    .join("");
  const level = data?.lower
    ? `<button class="chip" data-level>${trainer.level ? "Lower level" : "Upper level"}</button>`
    : "";
  const plan = `${trainer.map}${trainer.level ? "_lower" : ""}`;
  const learn = trainer.mode === "learn";
  const labels = placesHere()
    .map((p) => {
      const shown = learn || trainer.answer?.names?.includes(p.name);
      const tone = trainer.answer?.right === p.name ? "right" : trainer.answer?.wrong === p.name ? "wrong" : "";
      return shown
        ? `<span class="place ${tone}" style="left:${p.x * 100}%;top:${p.y * 100}%">${text(p.name)}</span>`
        : "";
    })
    .join("");

  let side = `<p>Tap <b>Quiz</b> to test yourself with ${QUESTIONS} areas.</p>`;
  if (!data) {
    side = "<p>Loading…</p>";
  } else if (!data.places.length) {
    side = "<p>This map has no named areas.</p>";
  } else if (!learn && trainer.answer?.done) {
    side = `${huge(`${trainer.right} of ${QUESTIONS}`)}<p>${trainer.right >= 8 ? "You know this map." : "Again? It sticks after a few rounds."}</p>
      <button class="main" data-mode="quiz">Again</button>`;
  } else if (!learn) {
    const result = trainer.answer
      ? `<p class="${trainer.answer.ok ? "good" : "bad"}">${trainer.answer.ok ? "Right" : `That was ${text(trainer.answer.wrong)}`}</p>
         <button class="main" data-next>Next</button>`
      : `<p>Tap it on the map.</p>`;
    side = `<span class="label">Where is</span>${huge(text(trainer.asked?.name ?? ""))}${result}
      <p class="tally">${trainer.right} of ${trainer.total} right</p>`;
  }

  box.innerHTML = `<div class="top">
      <div class="chips">${chips}</div>
      <div class="chips">${level}
        <button class="chip ${learn ? "on" : ""}" data-mode="learn">Learn</button>
        <button class="chip ${learn ? "" : "on"}" data-mode="quiz">Quiz</button>
        <button class="close">Close</button></div>
    </div>
    <div class="board">
      <div class="plan-box"><div class="plan" data-plan><img src="${art("overview", plan)}" alt="${text(data?.name ?? "")} from above">${labels}</div></div>
      <div class="side">${side}</div>
    </div>`;
  fitPlans();
}

function answerAt(event) {
  if (trainer.mode !== "quiz" || !trainer.asked || trainer.answer) {
    return;
  }
  const area = event.target.closest("[data-plan]").getBoundingClientRect();
  const x = (event.clientX - area.left) / area.width;
  const y = (event.clientY - area.top) / area.height;
  const nearest = placesHere().reduce((best, p) =>
    Math.hypot(p.x - x, p.y - y) < Math.hypot(best.x - x, best.y - y) ? p : best,
  );
  const ok = nearest.name === trainer.asked.name;
  trainer.total += 1;
  trainer.right += ok ? 1 : 0;
  trainer.answer = {
    ok,
    right: trainer.asked.name,
    wrong: ok ? null : nearest.name,
    names: ok ? [nearest.name] : [nearest.name, trainer.asked.name],
  };
  drawTrainer();
}

$("#trainer").addEventListener("click", (event) => {
  const target = event.target.closest("button, [data-plan]");
  if (!target) {
    return;
  }
  if (target.matches(".close")) {
    $("#trainer").hidden = true;
  } else if (target.dataset.placeMap) {
    openTrainer(target.dataset.placeMap);
  } else if (target.dataset.mode) {
    startMode(target.dataset.mode);
  } else if (target.hasAttribute("data-level")) {
    trainer.level = !trainer.level;
    startMode(trainer.mode);
  } else if (target.hasAttribute("data-next")) {
    if (trainer.total >= QUESTIONS) {
      trainer.answer = { ...trainer.answer, done: true };
    } else {
      ask();
    }
    drawTrainer();
  } else if (target.hasAttribute("data-plan")) {
    answerAt(event);
  }
});

// ---------- Watching a match: everyone's numbers and places, only for GOTV, demos and spectating ----------

function drawBroadcast(game) {
  const b = game.live.broadcast;
  const player = (p, side) => `<div class="who ${p.alive ? "" : "dead"}">
      <span class="health ${side}" style="--level:${p.health}%"></span>
      <b class="cut">${text(p.name)}</b>
      <span class="cut">${text(p.weapon ?? "")}</span>
      <span>$${p.money.toLocaleString("en-US")}</span>
      <span>${p.kills} / ${p.assists} / ${p.deaths}</span>
    </div>`;
  const team = (t) => `<div class="team ${t.side.toLowerCase()}">
      <h2><span class="cut">${text(t.name)}</span><b>${t.score}</b></h2>
      ${t.players.map((p) => player(p, t.side.toLowerCase())).join("")}
    </div>`;
  const dots = b.teams
    .flatMap((t) =>
      t.players
        .filter((p) => p.alive && p.spot && !p.spot.lower)
        .map(
          (p) =>
            `<i class="dot ${t.side.toLowerCase()}" style="left:${p.spot.x * 100}%;top:${p.spot.y * 100}%"><span>${text(
              [...p.name].slice(0, 6).join(""),
            )}</span></i>`,
        ),
    )
    .join("");
  const plan = b.radar
    ? `<div class="plan-box"><div class="plan"><img src="${art("overview", b.radar)}" alt="Map from above">${dots}</div></div>`
    : "";
  return `<div class="watch">${plan}<div class="teams">${b.teams.map(team).join("")}</div></div>`;
}

// ---------- What Steam says: an update, a new season, the news ----------

function drawSteam() {
  const steam = state.steam;
  if (!steam) {
    return "";
  }
  const lines = [];
  if (steam.update) {
    const share = steam.update.share == null ? "" : `, ${Math.round(steam.update.share * 100)}%`;
    lines.push(`<p class="update"><b>${steam.update.paused ? "CS2 update paused" : "CS2 is updating"}</b>${share}</p>`);
  }
  if (steam.season) {
    const added = steam.season.added.length ? `${steam.season.added.map(text).join(", ")} in` : "";
    const removed = steam.season.removed.length ? `${steam.season.removed.map(text).join(", ")} out` : "";
    lines.push(`<p><b>New Premier season</b> ${[added, removed].filter(Boolean).join(", ")}</p>`);
  }
  if (steam.news) {
    const title = text(steam.news.title);
    const link = steam.news.url?.startsWith("https://")
      ? `<a href="${text(steam.news.url)}" target="_blank" rel="noopener noreferrer">${title}</a>`
      : title;
    lines.push(`<p><b>CS2 news, ${text(steam.news.date)}</b> ${link}</p>`);
  }
  return lines.length ? `<div class="steam">${lines.join("")}</div>` : "";
}

// ---------- Taps ----------

document.addEventListener("click", (event) => {
  const button = event.target.closest("button");
  if (button?.dataset.card) {
    openCard(button.dataset.card);
  } else if (button?.hasAttribute("data-trainer")) {
    openTrainer();
  }
});
