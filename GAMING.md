# Orbit · gaming update

Orbit is a development branch. See ORBIT.md for feature coverage and migration. Use a test account before deployment.

## Game profiles

Open Play > Game profiles. Close the game first. Keep copies of any configs you care about. New presets are candidates for comparison and have no measured advantage.

- Fortnite reads the standard WindowsClient GameUserSettings.ini. Competitive sets recognized shadow, post-processing, effect, foliage, reflection and global illumination groups to 0. Balanced sets them to 1. Import reads only those groups from another INI. Missing, duplicate, commented or unsupported values are skipped. The game may ignore entries in some rendering modes. Sensitivity, resolution, keybinds, rendering API and FPS cap stay unchanged. Restore swaps the last saved file back only if both files still match. If the game has rewritten the file, compare the adjacent .orbit.bak manually.
- Roblox desktop uses the existing SavedQualityLevel token in GlobalBasicSettings_13.xml. Competitive sets 1, Balanced sets 5. Restore returns to the preceding value, including Automatic. No FastFlags or client patches. Other app versions or cloud settings may ignore the selection. Check the in-game slider.
- Other supported games reads compatible Unreal scalability groups or existing Minecraft Java options. Only supported graphics values are copied. Choose a reference from the same game and version.
- Compare three or more alternating warm runs of the same replay and settings. Record 1% and 0.1% lows, frame times and driver latency with existing tools. Revert if stability or image clarity worsens.

## KovaaK's

Use Game profiles > Orbit theme with KovaaK's closed. No Python required. CuteTool searches Steam libraries and asks for a game folder only for missing or ambiguous installs. With the game closed, copy it into the game's FPSAimTrainer/Saved/SaveGames/Themes folder inside the Steam installation, then select Orbit in the game. It uses a crimson sky, matte warm charcoal surfaces and a uniform ivory enemy. The six head/body states match, hit and look-at recoloring are off and glow factors match. Lighting, scenario overrides and individual visibility can still affect performance. The theme alone does not edit input or engine settings.

For full import, select Southtowne in Game profiles. Undo import uses the same native detection. The optional Kovaaks.py command line helper still needs Python. A network connection is required. The helper downloads data directly from https://github.com/southtowne/Kovaaks-Settings-Import/tree/3b43465677ebd2f1033af810c7ec64c75a8948f1 and checks 146 Git blob IDs. No upstream batch file is run. Existing files are backed up in %LOCALAPPDATA%/CuteOS/Kovaaks. Select one Engine.ini and one Palette.ini or keep your current choices. Only one of each can be active. All 35 themes, 67 crosshairs, 38 sounds and Orbit are copied. Choose Keep for both to avoid changing engine or interface settings. The input-related config may change gameplay. Undo import uses the original game and backup folders and skips later edits. Roll back newest first. If GitHub is unavailable or changes archive contents the helper stops.

## Moondrop LAN

Hardware > Audio. Use Music EQ setup if Equalizer APO is missing. Attach only your intended output. Use Clarity for already boosted tracks and Air for a little more low-end weight on Bladee or Ecco2k. Existing profiles are retained until selected. Original loads the previous bundled tuning. Restore swaps with the last profile. The on/off switch applies system-wide including games. The standalone LAN files can also be loaded one at a time in Equalizer APO. Avoid stacking with another EQ. Start at low volume and compare at matched perceived loudness.

Both presets use a -3.5 dB preamp. The modeled combined filter peak is -2.04 dB for Clarity and -2.00 dB for Air across the tested sample rates. This describes the digital EQ only. It cannot repair clipping baked into a song. Listening and fit still matter.

## Transfer liked songs

Optional. Runs on demand using Python 3.10+ standard library. Run from Hardware > Audio or python -I TransferLikes.py in PUPPYTOOL. No accounts are linked or changed by installing this package.

1. Supply a public SoundCloud profile or /likes link. Do not enter account passwords. A SoundCloud developer app client ID and secret are needed. New app registration requires Artist Pro. https://developers.soundcloud.com/docs/api/register-app
2. Create a Spotify developer app and register exactly http://127.0.0.1:43817/callback. Personal access requires Spotify Premium for the app owner. Enter only the Spotify client ID, then sign in through Spotify. The helper requests user-library-modify. Keep credentials private. They are used in memory only.
3. Review the matches and exclude any wrong row numbers. Exact ISRC or unambiguous normalized artist/title and similar duration are required. Unmatched edits, remixes and SoundCloud exclusives are skipped. No audio is transferred. Only typing SAVE writes matches to Spotify Liked Songs. Cancellation before SAVE writes nothing. A network interruption after saving begins can leave a partial import. No songs are removed. A rerun may save existing likes again.
4. Requests go to the SoundCloud and Spotify APIs. Artist and track search terms are sent to Spotify. No independent server is used. Large libraries can exceed rate limits or token lifetime.

## Test status

Run python checks/verify.py from this package root to repeat fixture tests. No account login is used. The tests use synthetic files for archive integrity, rollback, profile combinations and track matching. Native Windows compilation, Windows UI, live accounts, live GitHub archive download, in-game appearance, actual frame times and listening tests are unverified.
