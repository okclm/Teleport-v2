# Teleport

### What is it?

This project is a MelonLoader-based mod for [The Long Dark](https://www.thelongdark.com).
A video game developed by [Hinterland Games](https://hinterlandgames.com/).

### Features

It provides a teleport function which allows you to move the player's location to a specified X, Y, Z (Vector3) location.
The mod sets up an HTTP listener on localhost:8080 with Endpoint: /teleport?scene=...&x=...&y=...&z=...

This allows you to specify the region (scene) you want to target along with the specific X, Y, Z (Vector3) location.

The mod checks if the requested scene matches the current active scene.  
If it does not, no teleport action is taken and a message is returned indicating why the teleport request was ignored.

If the requested scene matches, the mod teleports the player, ensuring snapping to the ground, and preserving player rotation value.

### Options

The mod includes configurable options that can be adjusted through a settings menu in-game.
<img width="1920" height="1080" alt="image" src="Options Screenshot.png" />

### Installation

<!-- >- **Install** [[ModSettings](https://github.com/DigitalzombieTLD/ModSettings/releases/tag/v2.0)] **and it's dependencies.** -->
<!-- - **Install** [[ModSettings](https://github.com/DigitalzombieTLD/ModSettings/releases/latest)] **and it's dependencies.** -->
- **Drop the** **.dll** **file into your mods folder**.
- **Enjoy**!