# Caravan

Quest with every character on this PC as one group.

Each game client runs Caravan. The clients find each other automatically (local port 49011), one is the
leader, and the group travels, fights and does the main story together:

- The group always goes to the objective of whoever is furthest behind in the story.
- The leader does not move on while anyone is far behind, dead, hurt or still loading.
- Anything that attacks one character is attacked by all of them; healers keep people up.
- A character only uses a quest objective once it is there with the group.

Objectives come from the game itself (Main Scenario guide, quest log, map markers), not from hand-written
routes. When a character cannot work out a step it says `STUCK: ...` in the window instead of guessing.

## Install

In game: `/xlsettings` > Experimental > Custom Plugin Repositories, paste this link, tick it and save:

    https://raw.githubusercontent.com/Lestoli/Caravan/main/repo.json

Then open `/xlplugins`, search for Caravan and install it. Updates arrive through the plugin installer like any
other plugin: every change pushed to this repository is built and published automatically.

If Caravan is already loaded on that PC as a dev plugin, remove its entry under Dev Plugin Locations first, or the
two copies will clash.

## Build it yourself

Only needed for working on the plugin. Install the .NET 10 SDK, start the game through XIVLauncher with Dalamud at
least once, then run `build-caravan.cmd`. ECommons (by NightmareXIV, MIT licence) is included in the `ECommons`
folder.

## Needs

- **vnavmesh** on every client (does the pathfinding).

## More than two clients

The game refuses to start a third copy of itself while two are already running. Caravan lifts that: a few seconds
after a client starts (once Dalamud has loaded Caravan) it gives up its place, and the next client can open. When
starting many clients, start the next one only after the previous one has reached the title screen. Turn this off
under Settings.

## Use

1. Log all characters in and put them in the same zone.
2. `/caravan` on any client. Every linked character shows up in the list.
3. Tick "Full" for the characters on paid accounts. They send the party invites; two are needed to split for dungeons.
4. On the client that should lead: "Make this character the leader".
5. "Start everyone". "Stop everyone" (or `/caravan stop`) stops all clients at once.

## Parties and duties

Parties are formed automatically: one party of everyone in the open world, and two parties of up to four when
the story asks for a dungeon or trial. Each party queues, enters, clears and leaves, then everyone re-joins.
Inside a duty there are no hand-written routes: the tank goes to the nearest enemy, then to the nearest thing
that can be used, and the rest stay with it. Boss mechanics are not dodged.

## Instances

A crowded zone is split into numbered copies, and characters in different copies cannot see each other. The
character list shows the copy each one is in, after the zone name. A character that is in a different copy from
the main client walks to the zone's aetheryte and picks the main client's instance from its menu, and the leader
waits until everyone is together. A character that cannot get there after several tries gives up for five minutes
so the group is not held up. The main client never moves; if it is in another zone, the leader is used instead.
Turn this off under Settings.

## Windows

Open Windows in the Caravan window, pick a layout and press "Arrange all windows": every client moves its own
game window into place (the game must be in Windowed mode). Layouts: a grid that fills one monitor, one big main
window with the rest around it, the main window on one monitor with the rest gridded on the next, a grid across
every monitor, and a grid that keeps each window 16:9. In the character list, "Main" swaps which client gets the
big window and "Show" brings a client to the front. Optional: mute every client but the main one, and put the
character's name in each window's title.

The game normally refuses to make its window smaller than 1024x720, which is bigger than one slot when eight
clients share a monitor. Caravan lowers that limit on each client before placing its window, so the windows can
shrink to fit and tile edge to edge.

The client where you press Arrange decides who gets which slot and sends that list to the rest, so every client
agrees. A character keeps its slot until you press Arrange again, even while it is offline. With "Take the slot
again after a restart" ticked, a client moves back into its slot when it logs in, and a newly started client is
given the next free one. "Minimise all but the main window" sends the other clients to the taskbar.

If a window still does not fit, the Windows section says what size it asked for and what it got, and "Write
problem report" records the same for every client.

## Performance

Open Performance in the Caravan window. Everything here applies to every client except the main one, and is sent
to all clients when you press "Apply to all clients" (or "Best performance": 20 fps and lowest graphics on the others, 60 fps on the main client, hidden interface).

- **Frame rate caps.** One for the other clients and one for the main client. An uncapped main client takes as
  much of the graphics card as it can and leaves the rest stuttering. One of the other clients is not slowed
  while you are clicking in its window. Characters think once per frame, so below about 15 they react and walk worse.
- **Lowest graphics.** 3D resolution scaling, shadows, anti-aliasing, grass, water and similar effects go to their
  cheapest setting.
- **Below-normal processor priority.** The main client and the rest of the PC get the processor first. Only for a
  PC with power to spare: on one that is already at its limit the other clients get almost no time and freeze.
- **Hidden interface.** The other clients show no interface or chat at all. The main client hides everything
  except the quest list and the Main Scenario guide. Windows are only hidden from view, so quest dialogue is still
  answered. "UI" in the character list (or `/caravan ui` typed on that client) shows one character's interface and
  hides it again, and a character that is waiting for you to click something shows everything until that is done.
- **Fewest characters.** Character and Object Quantity at its minimum. This can hide people and NPCs in a crowded
  city, so it is not part of "Best performance".
- **Own processor cores.** Each of the other clients is kept to its own set of cores.

All clients share one FFXIV.cfg, and whichever client closes last saves its graphics for everyone. Each client
therefore remembers its own settings from before they were lowered, and the main client puts its own back when
it starts. If you change the main client's graphics by hand, press "Keep this client's graphics as they are now".

Rendering is not switched off completely; the frame cap and lowest graphics are what save the most.

## Rotations and dodging

Every job is played from a priority list in plain text, one button per line, first usable line wins:

    Riot Blade | lit
    Aero | target lacks Aero/Aero II/Dia 3 & target hp > 10
    Cure II | ally hp < 50

Built-in lists: PLD, WAR, WHM, SCH, SMN, BLM, BRD, DRG, MNK, NIN (and their starting classes). To preset your own,
open Rotations in the window, export the built-in lists, edit `<JOB>.txt`, and press Reload. The conditions are
listed at the top of `Caravan/Rotation/Engine.cs`.

Characters walk out of enemy circle, cone, line and donut attacks while they are being cast (cone angles and donut holes are read from the attack's floor marker), and keep pressing instant
buttons while they move.

## Not in this build yet

- Choosing a quest reward (the character says so and waits for one click).
- Changing class, emote steps, flying.
- Rotations tuned against top logs, and jobs from Heavensward onwards. Ninja has no ninjutsu yet.
- Dodging attacks that have no cast bar (puddles left on the ground, untelegraphed hits), donuts whose floor marker does not give the hole size, and stack or spread markers.
