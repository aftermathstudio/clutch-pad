"use strict";

// The setup page of Clutch Pad on Linux. It only talks to Clutch Pad on this computer.

const $ = (selector) => document.querySelector(selector);
let state = null;
let discordOpen = false;
let busy = false;
let askedForCode = false;
let firstVersion = null;
let updating = false;

async function post(action, body) {
  const response = await fetch(`/setup/${action}`, {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-Clutch-Pad": "1" },
    body: body ? JSON.stringify(body) : undefined,
  });
  return response.ok
    ? response.json()
    : { problem: "Clutch Pad did not answer." };
}

async function refresh() {
  try {
    const response = await fetch("/setup/state", { cache: "no-store" });
    if (!response.ok) {
      throw new Error();
    }
    state = await response.json();
  } catch {
    if (updating) {
      $("#update-text").textContent = "Starting the new version…";
      return;
    }
    document.body.classList.add("gone");
    $("#problem").hidden = false;
    $("#problem").textContent =
      "Clutch Pad is not running. Start it again from your apps menu.";
    $("#pair").hidden = $("#paired").hidden = true;
    return;
  }

  // After an update the new version answers: load its page.
  firstVersion ??= state.version;
  if (state.version !== firstVersion) {
    location.reload();
    return;
  }
  if (updating) {
    updating = false;
  }

  if (state.paired === 0 && !state.code && !askedForCode) {
    askedForCode = true;
    await post("code");
    return refresh();
  }

  draw();
}

function draw() {
  const s = state;
  $("#version").textContent =
    `Clutch Pad ${s.version} for Linux. Free and open source.`;

  // The coloured side: pairing, or how many tablets are in.
  const side = $("#side");
  side.className = s.problem
    ? "bad"
    : s.code
      ? ""
      : s.tablets > 0
        ? "good"
        : "calm";
  $("#problem").hidden = !s.problem;
  $("#problem").textContent = s.problem ?? "";
  $("#pair").hidden = !s.code || !!s.problem;
  $("#paired").hidden = !!s.code || !!s.problem;
  if (s.code) {
    const qr = $("#qr");
    const source = `/setup/qr.png?c=${s.code.replace(" ", "")}`;
    if (qr.getAttribute("src") !== source) {
      qr.src = source;
    }
    $("#address").textContent = s.address;
    $("#code").textContent = s.code;
  }
  $("#count").textContent = s.tablets > 0 ? s.tablets : "";
  $("#count").hidden = s.tablets === 0;
  $("#count-text").textContent =
    s.tablets === 1
      ? "tablet is connected."
      : s.tablets > 1
        ? "tablets are connected."
        : "Open Clutch Pad on your tablet.";

  // Counter-Strike 2
  const g = s.game;
  const ready = g.feed && !g.restart;
  mark(
    $("#game-state"),
    g.receiving ? "Connected" : ready ? "Ready" : "Needs you",
    ready ? "good" : "wait",
  );
  const pictures =
    g.pictures != null
      ? ` Copying the map pictures from your game: ${Math.round(g.pictures * 100)}%.`
      : "";
  $("#game-text").textContent = !g.found
    ? "CS2 was not found on this computer. Install it with Steam, then start Clutch Pad again."
    : !g.feed
      ? "The match feed could not be set up. The log says why."
      : g.restart
        ? "Almost ready. Close CS2 and start it again, once." + pictures
        : g.receiving
          ? "Your matches show on the tablet by themselves." + pictures
          : "Start CS2 as always, there is nothing to set up in the game." +
            pictures;
  $("#season").hidden = g.season.length === 0;
  $("#season").textContent =
    `Premier maps this season: ${g.season.join(", ")}.`;
  $("#extras").textContent = g.console
    ? "Match found alerts and damage per round are on."
    : "Optional: for a match found alert on the tablet and your damage per round, add -condebug to the launch options of CS2 in Steam (right-click CS2, Properties). It only makes the game write its console to a file.";
  $("#copy-option").hidden = g.console;

  // Discord
  const d = s.discord;
  const talking = d.setUp && d.ready;
  mark(
    $("#discord-state"),
    !d.setUp ? "Optional" : talking ? "Connected" : "Waiting",
    !d.setUp ? "" : talking ? "good" : "wait",
  );
  $("#discord-text").textContent = busy
    ? "Connecting. Choose Authorize in the window of Discord."
    : d.setUp
      ? talking
        ? "Your voice call shows on the tablet."
        : "Waiting for the Discord program on this computer."
      : "See who is talking, set the volume of each friend, mute and deafen, all from the tablet.";
  $("#discord-start").hidden = d.setUp || discordOpen;
  $("#discord-forget").hidden = !d.setUp || busy;
  $("#discord-steps").hidden = d.setUp || !discordOpen;
  $("#redirect").textContent = d.redirect;

  // A new version
  const u = s.update;
  $("#update").hidden = !u.available;
  if (u.available) {
    const working = u.progress != null || updating;
    $("#update-text").textContent =
      u.progress != null
        ? `Downloading version ${u.available}: ${Math.round(u.progress * 100)}%`
        : `Version ${u.available} is out. You have ${s.version}.`;
    $("#update-more").textContent =
      u.problem ??
      "Takes a few seconds. Clutch Pad starts again by itself; your tablet reconnects.";
    $("#update-now").disabled = working;
  }

  for (const box of document.querySelectorAll("[data-option]")) {
    box.checked = !!s.options[box.dataset.option];
  }
}

function mark(element, words, tone) {
  element.textContent = words;
  element.className = tone;
}

async function copy(text, button) {
  try {
    await navigator.clipboard.writeText(text);
    button.textContent = "Copied";
  } catch {
    button.textContent = text;
  }
}

function keysChanged() {
  $("#discord-connect").disabled =
    busy ||
    $("#client-id").value.trim().length < 16 ||
    $("#client-secret").value.trim().length < 16;
}

document.addEventListener("click", async (event) => {
  const button = event.target.closest("button, a");
  if (!button) {
    return;
  }

  if (button.dataset.act) {
    if (
      button.dataset.act === "forget-tablets" &&
      !confirm("Forget all tablets? Each has to scan a new code.")
    ) {
      return;
    }
    if (
      button.dataset.act === "quit" &&
      !confirm("Quit Clutch Pad? The tablet stops until you start it again.")
    ) {
      return;
    }
    await post(button.dataset.act);
    if (button.dataset.act === "quit") {
      document.body.innerHTML =
        "<main class='bye'><p class='lead'>Clutch Pad has stopped. Start it again from your apps menu.</p></main>";
      return;
    }
    return refresh();
  }

  if (button.dataset.open) {
    event.preventDefault();
    await post("open", { what: button.dataset.open });
    return;
  }

  if (button.dataset.kind) {
    for (const other of document.querySelectorAll("[data-kind]")) {
      other.classList.toggle("on", other === button);
    }
    for (const list of document.querySelectorAll("[data-steps]")) {
      list.hidden = list.dataset.steps !== button.dataset.kind;
    }
    return;
  }

  if (button.id === "copy-option") {
    return copy("-condebug", button);
  }
  if (button.id === "copy-redirect") {
    return copy(state.discord.redirect, button);
  }
  if (button.id === "update-now") {
    button.disabled = true;
    const answer = await post("update");
    if (answer.started) {
      updating = true;
      $("#update-text").textContent = "Starting the new version…";
    }
    return refresh();
  }
  if (button.id === "discord-start") {
    discordOpen = true;
    draw();
  }
});

document.addEventListener("change", async (event) => {
  const box = event.target.closest("[data-option]");
  if (box) {
    await post(box.dataset.option, { on: box.checked });
    refresh();
  }
});

$("#client-id").addEventListener("input", keysChanged);
$("#client-secret").addEventListener("input", keysChanged);

$("#discord-steps").addEventListener("submit", async (event) => {
  event.preventDefault();
  busy = true;
  keysChanged();
  $("#discord-problem").hidden = true;
  draw();
  const answer = await post("discord", {
    id: $("#client-id").value,
    secret: $("#client-secret").value,
  });
  busy = false;
  if (answer.problem) {
    $("#discord-problem").textContent = answer.problem;
    $("#discord-problem").hidden = false;
  } else {
    discordOpen = false;
    $("#client-id").value = $("#client-secret").value = "";
  }
  keysChanged();
  refresh();
});

refresh();
setInterval(refresh, 1500);
