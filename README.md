# Open Dispatcher

A Derail Valley mod by mantismax. You drive, and a friend throws your switches from a web browser.
Your friend doesn't need the game or any other program.

**Test version 0.1.6.** Made for Derail Valley Build 99.

## Before you host: open the port once

Friends reach your computer through your router, so it needs one rule. You only do this once.

1. Open your router's settings page and find **Port forwarding**.
2. Forward **TCP port 7245** to the computer you play on, also to port 7245.
3. If you can, give that computer a fixed (reserved) address on the router, so the rule keeps working.

If you pick another port in the mod's settings, use that number in the rule instead.

The mod never changes your router. When you open the room, it checks whether the port works and tells you.

## Host a session

1. Install the mod with Unity Mod Manager. Turn off Remote Dispatch if you have it.
2. Load a save. The map only works once you are in the world.
3. Press Ctrl+F10, find Open Dispatcher, and click **Open to friends**.
4. Click **Copy invite** and send the link to your friend.
5. When your friend asks to join, let them in as a **dispatcher** (throws switches) or a **viewer** (only looks).

Click **Open the map**, or the web icon in the mod list, to see the map yourself. The icon shows once you are in the world. Its **Lobby** button is where you open the room, copy the invite, answer friends and remove them.

## Join a session

Open the link, type your name, and wait for the driver to let you in. Click a switch on the map to throw it.

## If a friend can't connect

- Read what the mod says next to the room code, and use **Check my port** after you change something.
- Some routers can't be tested from inside your home. To be sure, try the invite on a phone with Wi-Fi off.
- If the mod can't find your public address, type it under settings in the mod menu.
- Windows may ask if Derail Valley may use the network. Allow it.
- Some internet providers share one address between homes. Then friends outside can't reach you directly.

## Good to know

- Nobody sees your map until you let them in. Everyone is sent away when you stop hosting,
  leave the save or quit. Your router rule stays, but nothing answers there while the game is closed.
- Nobody can drive your train from the map.
- The invite holds your internet address, so send it only to people you trust. The mod never shows the
  address on screen.
- The connection is plain HTTP, so it isn't encrypted. Don't type a password anywhere on it. It never asks for one.
- The mod sends nothing to its author or to any other service.

## Cars at far stations

- The game only makes jobs and cars for stations you are near, so a far station is empty on the map.
- Persistent Jobs keeps them, but version 4 takes cars at far stations out of the world until you come back.
  The map still shows those cars, where they stand, with a dashed edge.

## Build it yourself

You need the .NET 8 SDK and the game. Run `build.ps1`. If the game isn't in the usual Steam folder,
set the `DvInstallDir` environment variable first. The tests in `Tests` run without the game and need Node 22 or newer.

## License

MIT. See LICENSE and CREDITS.md.
