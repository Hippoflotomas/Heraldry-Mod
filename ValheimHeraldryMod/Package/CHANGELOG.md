## Version 1.8.0
### New
- **Ship sails**: the Raft, Karve, Longship and Drakkar sails can carry arms. **Shift+E** on the mast (E there is
  the game's "Hold fast"; the same key setting as tagged pieces). Inside a ward you need ward access; outside one,
  only the ship's builder can paint it, and a ship with no recorded builder can only be painted inside a ward.
  Paint costs as banners. The sail keeps its vanilla look until painted; clear the blazon to go back.
  - The Raft's hide keeps its ragged edges and holes, and the arms are laid out inside them.
  - A painted Drakkar gets a whole sail (the vanilla one is torn away at the bottom). Unpainted Drakkars look as
    before.
- `heraldry_info`, `heraldry_export`, the radial menu's Heraldry page and the charge commands work on a ship's sail.

## Version 1.7.0
### New
- **Heraldry in the radial menu**: a ninth entry on the radial menu's main ring, for controller and keyboard players
  alike. On whatever you're looking at (or your own shield): **Get** its charge pictures, **Get all (N)** that are
  waiting, **Block** or **Unblock** a picture, and **Save arms** to your saved list. Entries that can't be used are
  greyed, with the reason shown. With several pictures on one thing, a further page lists them by name, "All" first.
- The "pictures you haven't got" messages now point to the radial menu (the console commands still work).

### Changed
- A hex colour inside a tartan threadcount (`#2a6041`) is now marked as an error rather than "not supported yet":
  threadcounts take colour codes only (R, DB, LG ...), to keep blazons short. The stripe was never drawn, so existing
  arms look the same.

## Version 1.6.0
### New
- **Canton and quarter**: a square in dexter chief (`a canton argent`), or sinister (`a sinister canton`). It sits
  below a chief and inside a bordure, can have lines (`a canton indented sable`), and can carry charges or an
  ordinary of its own (`a canton argent charged with a cross gules`). Field charges make room for a canton.
- **Inescutcheon**: a small heater shield at the centre (`an inescutcheon argent`), or one carrying whole arms of its
  own in round brackets (`an inescutcheon of (Gules, three mullets argent)`), one level deep. "Escutcheon" and "of
  pretence" are understood. Its arms count towards the complexity limit and are paid for in paint.
- **Semé**: any tincture strewn with a small charge (`Azure, semé of mullets or`, `a fess gules semé of mullets or`),
  including game items and your own pictures, and counterchanged on a divided field. Named forms: billetty, bezanty,
  platy, crusilly and annuletty.
- **Label and marks of cadency**: `a label of three points argent` (or five) across the chief, over everything; and
  a small mark at the honour point with `for difference` (`a crescent argent for difference`).
- **Saved arms as pictures**: the list under the blazon is gone (the box is taller now). **Load** opens a window with
  your saved arms as small shields, guild arms first. Star the ones you use most to keep them at the top; the bin
  asks "Sure?" before it deletes. Double-click (or pick and press Load) to put arms in the box, then Apply.
  Hover a tile for the full name and blazon. A warning mark means some of its charge pictures aren't on this computer.
- **Export**: *Export image* saves the arms as a PNG (in the object's own shape, a heater or a rectangle; transparent
  around it) in `Documents\ValheimHeraldryMod\Exports`, as big as banners are drawn here. *Copy text* puts the blazon
  on the clipboard. The console command `heraldry_export` does the same for whatever you're looking at.
- The compendium pages cover the new terms, saving, loading and exporting.

### Fixed
- **Lined bordures** (engrailed, indented, wavy, embattled…) now run along the edge: teeth stay square to their side
  and evenly spaced, each side gets a whole number of them so every corner turns cleanly, and embattled bordures
  have proper battlements instead of slanted spokes. Round shields keep their look, without the seam on the left.

### Changed
- An ordinary placed on another (`on a chief a fess`) is now marked as not drawn there yet (it used to be drawn on
  the field without a word). On a canton, quarter or inescutcheon it's drawn on it.

## Version 1.5.0
### New
- **Editing lock** (server setting `LockEditing`, off by default): players can look at arms but not change them.
  Banners, pieces and the herald's table open the blazon window greyed out, with "Arms must first be granted in
  this realm." Admins aren't locked. Made for servers where arms are granted (by a guild, a king, a quest): other
  mods can let a player edit through the API.
- **API version 2** (still experimental): read arms by slot from any player, armour stand or item stand
  (`GetSlotBlazon`), open the herald's table window without a table (`OpenTableEditor`), and ask whether editing is
  locked (`IsEditingLocked`). The API's editor calls ignore the editing lock. A full reference with examples is in
  the repository's `docs/API.md`.

### Fixed
- **"Counterchanged" on an undivided field** (`Azure, a mullet counterchanged`, or on a tartan or fretty field) was
  accepted and drew the charge solid magenta. It's now marked as an error in the editor: counterchanged needs a
  divided field to swap colours with.

## Version 1.4.0
### New
- **An API for other mods (experimental).** Called by reflection, so Heraldry Mod stays an optional
  dependency for them. Other mods can register paintable faces from code, read and write the arms on placed
  pieces, shields and tabards (no paint cost; the server's limits still apply), offer a guild's arms at the top of
  the saved blazons, get arms drawn as a texture, and open the blazon editor. A copy-in `HeraldryBridge.cs` and a
  guide are in the repository's docs. It's experimental for now: method names and behaviour may still change in
  later versions, so modders should expect to update their code. Nothing changes for players.

## Version 1.3.0
### New
- **Fretty and fretted**: `Argent, fretty gules` covers the whole field with an interlaced trellis;
  `fretted`/`fretty` after any ordinary or charge does the same to it (`Argent, a fess azure fretted or`).
  The trellis colour costs paint like any other.
- **Heraldry guide in the compendium** (open the inventory, then the compendium): eight pages on writing a blazon,
  colours, ordinaries, charges, scrolls and mottos, tartan, your own charges, and the charges the mod draws, all
  with examples. Client setting `CompendiumPages` hides them.
- **Hugin** has something to say the first time you come near a herald's table.

### Fixed
- **"Over all" did nothing on ordinaries.** It was accepted but ignored, so in
  `Azure, three mullets or, a bend gules over all` the mullets were drawn on top of the bend. Now an ordinary
  "over all" (before or after it: `..., over all a bend gules`) is laid on top of everything, and the charges are
  arranged as if it weren't there. "Over all" with nothing to apply to is now marked as an error.

## Version 1.2.0
Feature complete.
- Three more heraldic cloths, built from the vanilla hanging cloths: the heraldic curtain, the narrow heraldic
  curtain and the wide heraldic drape. Edited in place like the hanging banner.
- The build cost and crafting station of the heraldic banner and cloths are server settings (section `Recipes`,
  admin-only; defaults are the vanilla recipes).
- Their hammer-menu icons carry this mod's icon in the corner, so they're easy to tell from the vanilla pieces.
- Wide cloths keep their charges together (as on a shield) and get the full resolution on their long side.

## Version 1.1.1
- Fix: buttons and drop-downs in the blazon editor were hard to click (text labels were catching clicks meant
  for the controls under them, most of all the new pattern picker).
- Tagged faces (for other modders): up to four patterns per item or piece (`ValheimHeraldryMod_Face_1` … `_4`,
  unnumbered = 1; centre points numbered the same way), each with a full copy of its arms on every part that
  carries its number. The editor gets a pattern picker (greyed out when there's only one); each pattern is painted
  and paid for separately; inventory icons show pattern 1. Existing tagged items keep their arms.
- Tagged faces: `ValheimHeraldryMod_UseUVs` makes every tagged face use the modder's own UVs (for faces that wrap
  round); faces that can't be laid out flat are refused with a hint, strongly curved ones get a warning.
- `heraldry_info` and the other charge commands now see tagged pieces, and every pattern.

## Version 1.1.0
- Tartan: `tartan "K4 R24 K24 Y4"` (a traditional threadcount) wherever a tincture goes, woven as a 2/2 twill and
  centred on the arms. Each stripe gets its own colour swatch and checks in the editor; each colour costs paint.
- Mod page: videos of Basic mode, Advanced mode and making a tartan.
- Herald's table recipe: 10 wood and 6 leather scraps (the berries and guck are gone now that paints exist).

## Version 1.0.0
First public release.
- Heraldic banners: the vanilla hanging banner and a free-standing large standard, edited in place (E), ward
  access like signs.
- Herald's table: crafts paints and the heraldic tabard; Shift+E paints shields and tabards. Vanilla shields
  are painted in place, keeping quality and enchantments.
- Arms show in hand, on the back, on the ground, on item and armour stands, and on inventory icons.
- Blazon editor with a basic (dropdown) and an advanced (text) mode, live preview, underlined problems with
  explanations, colour swatches and saved arms.
- Field divisions, patterns, ordinaries, lines of partition, furs, hex colours, geometric charges, game trophy
  heads, any game item as a charge, placement and points of the shield, voided, fimbriated, counterchanged.
- Your own charge pictures (PNGs, masks for lines, claws and tongue, packs and atlases), passed between players
  through the server with each player's consent; personal block list and admin blacklist.
- Mottos on scrolls and ordinaries, in letters or runes; server toggle to hide them (admins still see them).
- Tattered banners and tabards, worn paint on shields.
- Paint costs mixed from five paints, all configurable.
- Tagged faces: other mods' shields and build pieces can be made paintable with a named object or material.
