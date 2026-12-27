# Render It! Plus (Cities: Skylines 1)

A fork of **Render It!** by keallu (public source, MIT licence) that aims to replace Lumina for
photorealistic city screenshots and play, with these additions:

1. **GTAO ambient occlusion** instead of the PostProcessing v1 AO. The profile checkbox
   "Ambient Occlusion (GTAO) Enabled" toggles it, "Edit" opens the GTAO panel, Alt+Shift+Z still works.
   GTAO settings are stored in `GTAO.xml`.
   "Normal-map relief in the ambient light" (GTAO panel, on by default, needs "Darken only the ambient light"): the
   ambient light follows the normal maps, also in the shade. Without it the relief is missing in open shade and
   comes out upside down where little ambient light arrives. It shows on walls and slopes, hardly on the ground.
   Next to no cost. Power lines, rotors, some particles and the sides of waves, which are drawn afterwards, take
   the sky's ambient colour on every side. On trees each leaf gets the mean of the light on its two faces.
2. **Contact shadows**: small sharp sun shadows where the shadow map is too coarse.
3. **Aerial perspective**: physically based air and haze (single scattering with Unreal Engine 5's
   atmosphere coefficients), with an optional thicker haze at the map edges.
4. **Local exposure**: before the tonemapper, bright areas (sunlit facades) are pulled down as a whole while their
   detail is kept, like Unreal Engine 5's Local Exposure.
5. **Sun step**: removes shadow flickering while the camera is still.
6. **Sky presets and simpler sky controls**, and finer wavelength sliders.
7. **Vanilla tonemapper controls**: brightness, gamma and contrast. **AgX** tonemapper in Color
   Grading, and optional dithering against 8-bit banding.
8. **Cubemap replacer**: day, night and outer-space cubemaps from Workshop packs.
9. **Game speed and day/night speed** (like Play It!), and a fixed time of day.
10. **Lightweight dynamic resolution**, so ReShade finds the depth buffer by itself.
11. **Physical Bloom** instead of the PostProcessing v1 bloom: energy-conserving lens bloom on the HDR image, before
   the tonemapper, with diffraction spikes from sun glints (formerly a separate mod). Settings in `PhysicalBloom.xml`.

Every slider (Extra tab, Lighting/Options sliders, Color grading, Colors, Anti-aliasing) also has a number field:
type the exact value and press Enter; the exact value is kept even off the slider's step.
Right-click a slider to reset it to its exact default.

Fixes compared to the original Render It!:
- Render It! attached to `Camera.main`. With Lumina's dynamic resolution that is a copy-only camera, so AO and TAA
  had no depth and the vanilla bloom/tonemapper were not found. Render It! Plus uses the CameraController camera.
- On leaving a game the original destroyed the camera's whole GameObject; now only its own component is removed.
- Double tonemapping: the default profile kept the vanilla tonemapper on *and* the Color Grading Neutral tonemapper,
  which then received an already compressed image (white 1.0 became 82% grey). If Color Grading uses a tonemapper
  (ACES or Neutral), the vanilla one now turns itself off.
- The Colors panel was destroyed twice and the Color Grading panel never.
- On first start your profiles are copied from `RenderItConfig.xml` (the original file is left untouched).

## Requirements and installation

- Cities: Skylines 1 on **Windows** (the new shaders are only built for Windows Direct3D 11 for now). On Mac/Linux, or
  without Direct3D 11, the shader effects stay off: the Extra tab says so in a grey line at the top and the log says
  why once.
- Only in a city being played (new or saved game, scenario started). In the asset, map, theme and scenario editors
  Render It! Plus does nothing (one line in the log), so the profile is never applied over a theme or map being edited.
- The **Harmony** mod from the Workshop (2.x).
- Install or update with the game closed. Settings: `RenderItPlusConfig.xml` (profiles and options) in the game's
  install folder (next to the original's `RenderItConfig.xml`), and `GTAO.xml`, `PhysicalBloom.xml`, `LocalClarity.xml`
  in the game's user data folder (next to the game's other settings).
- A release package contains: `RenderItPlus.dll`, `CitiesHarmony.API.dll`, `PostProcessing.dll`, `YamlDotNet.dll`,
  `Resources/Shaders/...`, `gtao.bundle`, `renderitplus.bundle`, `Defaults`, `RoadPictures` and the licence files.

## Default settings

The mod ships the author's own settings in `Defaults\` (next to `RenderItPlus.dll`): on the first start, each settings
file that does not exist yet (`RenderItPlusConfig.xml`, `GTAO.xml`, `LocalClarity.xml`, `PhysicalBloom.xml`) is
created from there, so a new user sees the same image with Render It! Plus on; "Everything off" (top left of the
panel, Alt+Shift+R) compares with the game. Existing files are never touched. Profiles of the original Render It!
(`RenderItConfig.xml`) are added to the shipped ones, renamed if a name is taken.

## Other mods

None of them is needed: apart from Harmony, Render It! Plus works alone. The support for other mods (for example the
paint of Intersection Marking Tool) is used only when they are there.

**Relight, Lumina, the original Render It!** do the same job and have priority: if one of them is enabled, Render It!
Plus stays off completely (no patches, effects, panels or profile) and a message in the city says why. Disable them in
Content Manager > Mods and restart the game to use Render It! Plus. Render It! can stay subscribed but disabled.

**Theme Mixer, Play It!, Cubemap Replacer, Fog Controller** can stay enabled, but Render It! Plus has priority for the
values both set. A message in the city lists where to change them ("Don't show again" hides it until the list of these
mods changes):
- Theme Mixer: exposure, Rayleigh and Mie scattering (Options tab > Lighting > Sky), sky tint (Extra tab > Sky), the
  color correction LUT when a profile is applied (Options tab > Post-Processing); sun glow and location only when
  ticked in Render It! Plus (Extra tab > Speed). Sun size multiplies the theme's. The rest (textures, water,
  moon, stars...) stays with Theme Mixer.
- Play It!: game speed if it is not 1, day/night speed if it is not "game", latitude and longitude if ticked (Extra tab >
  Speed). Whatever is left at its default here, and the weather, stays with Play It!.
- Cubemap Replacer: skipped, the cubemaps are in Extra tab > Cubemap (its Workshop packs are still used) and the horizon in
  Options tab > Environment > Fog.
- Fog Controller: Options tab > Environment > Fog.

Turn these off yourself:
- the standalone GTAO mod (double AO; a warning in the log)
- the standalone Physical Bloom and Local Clarity mods (if one is enabled, the built-in copy stays off and says so in the
  log; `PhysicalBloom.xml` and `LocalClarity.xml` are the same files, so the values carry over)
- any other dynamic resolution mod, if you use the DR here (Render It! Plus's DR does not start if the city camera
  already renders into another mod's texture, and says so in the log)
- any other mod that holds or moves the sun (for example a shadow TAA mod with its own sun step or jitter)

Found automatically (the matching section of Render It! Plus stops writing those values): Daylight Classic and Softer
Shadows (light colours), Clouds & Fog Toggler and Daylight Classic (fog).

Game options that a profile drives (Options > Graphics): a new profile starts from the game's own anti-aliasing and
colour correction (LUT) choices, as they were when the game started, instead of switching them off. The game saves
these options, so after a session with the mod they hold the last profile's choices. "Everything off" uses the game's
defaults (its anti-aliasing on, no LUT override).

## Contact shadows (Extra tab)

After Unity computes the sun's screen-space shadow mask, each pixel marches a few metres towards the sun over the
depth buffer (12 steps, fixed "interleaved gradient noise": no flicker with a still camera, no ghosting). The result
multiplies the shadow mask, so it only darkens direct sunlight; ambient light is left to the AO.

- The length in metres grows with distance and is then capped in pixels measured at 1080p (scales to 4K and to DR).
- Bias = minimum + per metre + depth slope (from the neighbouring depths): no stripes on ground seen at grazing angles.
  The ray starts one pixel out, so a pixel cannot shadow itself.
- Surfaces facing away from the sun (normal from depth) skip the march.
- Thickness: beyond it an object in front does not cast a shadow (avoids halos behind poles and trees).
- Features one pixel wide (far railings, wires) cast none and two pixels wide half: the depth buffer does not know their
  real width, so their shadow was too dark and flickered while the camera moved.
- Fades out over the last 25% of the maximum distance and towards the end of the ray (soft edge).
- Debug view shows contact shadows only; "Flip Y" if they don't line up with the objects.
- Like every screen-space technique, an occluder that is off-screen or hidden casts no shadow.

## Bounce light (Extra tab)

Screen-space diffuse global illumination, written from scratch: sunlit ground and walls light up the shaded
surfaces around them and tint them with their colour. Off by default. Legacy deferred + HDR only (as the game renders).

- The light source is the previous frame's lit image, moved onto the current frame with the two camera matrices
  (no ghosting: a texel is used only if it lies on the same surface, otherwise its light is "unknown"). Every bounce
  after the first comes for free, one frame later. The game's image holds, per unit of the light buffer's light,
  about a tenth of what the materials it shows would send back, and its lights are that much stronger (measured
  in the game: a pure red object 0.097, a light grey pavement 0.054): the picture is the same, but taken as they
  are those numbers leave nothing to bounce, so the image is scaled to the materials' own reflectance (x 10,
  `BL_REFLECTANCE`; "Bounced light intensity" trims it). The result is limited to what a white surface in full sun sends
  (the sun's light + the ambient light, never below what it sends under one unit of light): the sun mirrored
  towards the camera on a glossy surface is many times brighter, the camera sees it and the surfaces around do
  not receive it (without the limit a small glossy object threw coloured blocks on the walls around it). At night
  a wall that a street lamp makes send more than that is clipped too.
- Each point searches the screen along a few directions with a long radius of its own ("Radius (m)", default
  40 m; the search also ends at the edge of the image, and what it meets before that counts up to the whole
  radius, so also the buildings and trees across the street seen from close by). The hemisphere stands around the
  smooth normal of a curved surface (the game's normals averaged over a texel of the reduced grid, at most 25 degrees
  from the flat face; DirectX 11, with GTAO in "Darken only the ambient light" or with its "AO on trees" below 1), so
  an arch made of flat faces shows no steps of light, or far weaker ones in GTAO's other modes. The
  hemisphere of each direction is cut into 32 sectors of
  equal weight; every sample covers the sectors between its direction and the previous sample's when the two lie on
  the same plane (a continuous surface), otherwise only what the object itself would hide, taken to be as deep
  as its width on screen squared, in metres (0.3 to 2 m: 0.3 for a person, 2 for a car; what faces up and trees always
  2 m, and everything 2 m with GTAO in another mode than "Darken only the ambient light" and its "AO on trees" at 1, or
  with GTAO off): what is further behind an object standing in front (the wall behind
  a car, the ground under a canopy) stays open. A
  sector covered for the first time receives that sample's radiance, averaged over an area as wide as the gap
  between two steps (diffuse light, no mirror-like images of small coloured details). A surface facing away from
  the point shows a side the screen cannot see: the light of the side shown, turned to the hidden one, or unseen light
  where the side shown was not on screen in the previous frame.
- Unseen light, one rule for every surface the screen does not show (the back of an object, a building's far
  faces, what a ray through the sun's shadow map finds, ground the search did not reach). The screen is cut into
  16 x 9 zones; each holds the light on its surfaces in the shade (what they send, while the temporal accumulation is off), for those facing up, upright and down, the share
  in the sun of those turned towards it, and the average albedo of what faces up and of the rest, apart (one average for all while
  the temporal accumulation is off; leaning on the whole screen's where a zone shows few surfaces): a street out of view is not as light as the facade beside it, nor the facade as dark as the street. An unseen surface sends the entry of the zone around it for its own orientation, times its
  own albedo (over the zone's, while the accumulation is off), plus the sun on it as far as it is in the sun. The surfaces in the shade on screen
  already hold the sky, the bounce and the lamps that reach a surface in the shade there, so nothing is guessed
  apart from what the screen shows. Its albedo is that of the face of the same object that the screen does show
  (what it sent last frame over the light on it), so the hidden side of a red box sends red light; with no such
  face, the zone's. Whether it is in the sun: the sun's shadow map where it holds the surface, the point's own
  share right next to it (within 3 m, fading out by 6 m: the back of a box standing in front of a shaded wall is
  in that same shade), else the zone's share for that orientation.
- Sectors left open below the world's horizon are ground the search did not reach, not sky: unseen light from
  ground facing up, with the albedo of the ground found on that side. Ground is a surface that faces up and lies
  no higher than the lowest such surface the point has found (1 m and 5 cm per metre of distance are allowed): a
  roof, or the sunlit top of an object, is not what the ground beyond it looks like.
- A covered sector no longer sends the sky's ambient light: the part of the hemisphere left open is the share of
  the ambient light that still arrives. Bounce light and GTAO split the work so that no long search runs
  twice: where bounce light is applied, GTAO leaves its wide layer out (the long search is this one) and
  keeps the small scale, its fine layer on the full-resolution image; beyond the bounce's fade (1.5 to 4 km)
  GTAO's wide layer stays. The two scales overlap: what is larger than a few texels of this search and nearer than
  the fine layer's radius (a cornice, a recess of half a metre seen from close by) is found by both and the two
  results are multiplied, so such a crease comes out darker than either says; GTAO's fine layer intensity sets
  how much. GTAO in "Darken only the ambient light" applies the whole effect itself: its fine
  layer darkens the bounce as well as the sky's light (a cornice hides the street from the wall under it as it
  hides the sky, and a surface facing down receives no sky at all, only the bounce), so it takes the bounce and
  the share at full resolution (`_RIPBL_Share`; `_GTAO_Bounce` in GTAO.shader) and multiplies both by its result;
  in any other case, GTAO off included, the bounce adds its light and takes the covered part away from the light
  buffer itself, so the effect also works alone (GTAO's other modes multiply the finished image).
- Two strengths, one for each half of the effect. "Occlusion strength" (default 1) is how dark the covered sky
  leaves a surface: the share of the ambient light that still arrives, as a part of what that surface gets with
  nothing around it (a wall sees half the sky: an open wall stays as it is, at any strength), is raised to it
  (0 = nothing is covered, above 1 = darker); the ambient occlusion skips its wide layer all the same. "Minimum
  ambient light" (default 0.10) is the part of it that the most covered places keep. Under a parked car in open shade the
  true light, sky and bounces, is about 4% of the light beside the car, and the share found there is the true
  one. In the game that ground came out plain black, about 1%, and why is not established (one way it can
  happen: the share is applied by taking away an estimate of the game's ambient light, and where nearly all of
  it goes an estimate a few per cent too high leaves less than the share, or nothing). The minimum
  is added in squares, so nothing steps and a share above a quarter hardly moves (on level ground 0.03 becomes 0.10, 0.25 becomes
  0.27, 0.5 becomes 0.51); a choice of look and a margin, 0 = no minimum. "Bounced light intensity" scales
  the light sent back and nothing else: the sky that is covered does not depend on it (at a
  low intensity the shadows get darker, as if the surfaces around reflected less; with both at 0 the whole effect
  is off at once). Default 0.55: at 1 a surface reflects what its texture shows, and the game's textures are about
  twice as bright as the materials they stand for (a light grey pavement 0.54, real concrete about 0.3). A wall
  over sunlit ground gets 0.5 x the ground's reflectance x the light on the ground from it: at 1, with that
  pavement, more than twice what the sky gives it. One value for every city, since each has its own materials.
- On trees the effect is off while GTAO is on with "AO on trees" below 1 (which gives GTAO its mask of the trees):
  no search there, where a canopy of thousands of small planes made it the costliest, and the trees get the game's
  ambient light under GTAO's two layers at the "AO on trees" strength, as without bounce light. GTAO then computes
  its wide layer on the trees and right beside them (at 0 not at all; its depth levels and blur run on the whole
  screen again), with its "Contrast" and "Nearby bounced light", which act on nothing else while bounce light is on. Ground seen through a small gap in a canopy gets no bounce light
  either: the game's ambient light under GTAO's fine layer at its full strength. With the slider at 1 the trees take
  the effect, but with GTAO in "Darken only the ambient light" they cast no rays through the sun's shadow map: over a
  forest those rays were nearly all that the trees cost (the whole effect 7.7 ms; 3.9 with "Sun's shadow map" off,
  3.2 with the trees out as well). Against the sun, seen from the street, the crowns come out somewhat darker than
  with the rays. (DirectX 11 only: elsewhere the trees take the whole effect.)
- The game's equator and ground colours stand for the half of the sky a wall cannot see and for the light the
  ground sends back: one flat estimate, for the image without effects. Where bounce light is applied, the share
  multiplies the light of the open sky alone, and the rest of the game's ambient is taken away: the bounce found
  in the image replaces that estimate instead of adding to it ("Ground color light" can hand a part back). The sky's light on a surface is the game's ambient
  on it less the ground's part (a surface facing down sees no sky: its colour is the ground's light): a surface
  facing up gets the zenith's colour, a wall the paler colour of the lower sky that the equator colour gives it
  (with the zenith's blue on every surface, every wall in the shade turned blue). The profile's colours are not
  changed.
- The result is added to the light buffer before the final pass, so the game multiplies it by the real albedo.
- Ground that the search does not reach (beyond the farthest it found, or hidden behind an object): with "Sun's
  shadow map" on, one ray per direction is first followed through the map, up to the radius, into those sectors
  below the horizon. What stops it is what they show: above all the sunlit facade across the street, out of view,
  which on the upper floors sends about half of the light that comes back (path-traced street, 2026-12-19: shaded
  facades from 20% too dark to 7%, 25-30% to 3% on the upper floors; undersides from 41% to 15%). Where nothing
  stops it, the map says whether the sun reaches the ground where that direction meets the ground's level, so
  the ground behind an object in the shade does not light the wall next to it like the sunlit ground beyond.
- "Light from hidden surfaces" was removed on 2026-12-19: one rule replaced the estimates it scaled (an old
  saved value is ignored).
- "Ground color light" (default 0): a control of look. With bounce light on, the light a surface gets from below
  is the bounce found around it, in place of the game's ground colour; this hands a part of it back. The trace
  leaves that part of the light that arrives from under the world's horizon out (found surfaces and unseen ones
  alike: the sectors below the horizon weigh that much less), and the same part of the game's
  ambient from below is added: the ground colour's light on the part of the surface's hemisphere that lies under
  the horizon (all of it facing down, half on a wall, none facing up). With a darker ground colour the undersides
  of cornices and balconies get darker, walls half as much. At 1, with nothing around, a surface gets the game's
  own ambient plus the bounce from above the horizon (but for the 3% of the ambient that always stays, and where
  the ground colour is brighter than the equator's, which the sky's part cannot go below zero to make up for).
  The ground colour's part is flat, as in the game: no search covers it, so under an arcade it is the same as in
  the open; only GTAO's fine layer (in "Darken only the ambient light") acts on it (on trees the effect is off), and
  GTAO's other modes darken the finished image. No cost.
- Best with GTAO set to "Darken only the ambient light". While bounce light is on, GTAO's own estimate
  ("Nearby bounced light", a fixed share of the ambient) is not used, its wide layer only
  where the bounce is not applied, and its contrast is 1.0 (the share above is a geometric visibility: a contrast
  on top would darken twice; measured against the path tracer by the GTAO tests). Except on trees with "AO on trees"
  below 1, where the bounce is off and GTAO works as without it. The saved values are kept.
- Computed at a quarter of the resolution (optionally half). Every texel searches in its own directions, with its
  own offsets (the blue noise of GTAO: a pattern repeated in every block of texels gave each block the same few
  directions, and wherever one of them started to find a bright wall the light jumped along a straight line: blades
  fanning out of the wall's edges, plain to see with "Sun's shadow map"); what is left is fine grain, removed by a
  4x4 blur that never crosses edges, an optional second blur ("Extra smoothing") and a third, wider one, which
  with the accumulation below works only on the texels that hold fewer than 8 frames, and then reaches twice as far
  (it spreads the light, the frames do not: on what has just come into view an even light is better to look at
  than one frame's blotches, for the 8 frames the history takes to take over). The result goes back to the
  full-resolution pixels from the four texels around each, those that lie on the pixel's own surface and face the
  way it does (the pixel's normal from the depth: eight more depth reads per pixel). Where the composite applies the
  effect (no ambient occlusion, or not in its "ambient light only" mode, or showing one of its debug views) it also
  removes the ambient light by that normal, no longer by the texels' blend; for the ambient occlusion's own pass the
  share's part of the sky is the game's own normal's (one more read), the normal that pass lights the surface by.
  Until 2026-12-19 the plane alone decided: the underside of a cornice, a few pixels high and within a texel's
  tolerance of the plane of the wall under it and of the cornice's front, took the light found for those two, which
  see the street, the buildings across it and the sky. A face narrower than a texel on which no texel stands still
  takes its neighbours' light (at a quarter of the resolution, a face less than four pixels high for part of its
  length); its share of the sky is its own normal's.
- Accumulation over time, with GTAO's "Temporal accumulation" on (one option and one set of frame counts for the
  two effects, also while GTAO itself is off): the noise is shifted every frame and each frame joins the average
  of the frames before, moved to where the camera now sees them. What one frame's directions miss (the blotches
  around small or far sources of light) the next frames find. A surface that was hidden, or an object that moved,
  starts again from the current frame; the share of the ambient light stays close to the current frame's (the shade
  of a car that has left drops at once to a trace; on thin objects, where the current frame is a texel or two of
  noise, the average is trusted instead), the light is simply averaged, so it follows a change with a delay of up
  to the frames kept. The bounce keeps four times GTAO's frame count for a still camera and twice its
  count for a moving one, 32 at most, which GTAO's default of 8 frames already reaches (its noise is blotches, not
  grains, and too short an average shows them boiling). Off: the noise stands still and nothing is kept.
- "Real building shapes" (off by default): instead of that guess (2 m at most), a building is as deep as it really is. The
  buildings' low-detail models (the game's own LOD meshes, plus a floor copied from their roofs, since many are open
  underneath) are drawn into a texture on the reduced grid that keeps, where the visible surface is itself a face
  of a model (within 1 m and two texels of it), the first of their faces behind it; when that is a face seen from
  inside, the sample also covers everything down to it, up to 2 km from the camera. Whatever else is on the
  screen, inside a model or further in front of one, is not the building (a tree in a courtyard, a car under a
  roof) and keeps that guess; what stands right against a model's face is still taken for it. That far face sends
  unseen light with the visible side's albedo, the sun's part taken from "Sun's shadow map" where that holds the
  face. When the far face does not look at the point the point sees another side of the building, taken to face
  the point. Buildings only: trees, vehicles, networks, props and procedural objects keep the
  guess. The models are put together on another thread, one mesh per 256 m block
  (`Extras/BuildingShapes.cs`); the main thread finds the blocks in view each frame and adds about two draw calls per
  block (typically 20-80 blocks). Path-traced tests (every object a box of known shape: an upper limit), a fixed 2 m -> real
  shapes: crossroads 0.104 -> 0.100, top view 0.100 -> 0.096 (shadows 0.140 -> 0.117), canopy 0.227 -> 0.222.
- "Sun's shadow map" (off by default): to make the sun's shadows the game also draws the scene as the sun sees it,
  and that view holds what the screen does not show (the top of a canopy seen from below, a building beside the
  screen whose shadow falls into it; procedural objects and props too). The map is copied when the game has drawn it
  and the game's matrices for it are written into a small texture, both on the GPU, from two command buffers on the
  sun (`LightEvent.AfterShadowMap`, `BeforeScreenspaceMask`), for the city camera only. For the sectors the screen
  left open to the sky, rays are followed through the copy, up to the whole radius also near the camera, where the
  search on screen stops at the edge of the image ("Sun's shadow map: quality": Low 1 ray per direction
  of 4 steps, Medium (default) 3 rays of 10, High 3 of 16 (6 and 10 before 2026-12-23: the figures below are with those); a crossing narrowed down by 6 halvings at every level).
  With three rays each is aimed into the sectors still open in its third of the slice, each sector as often as
  the others (which, and where in it, changes with the texel and the frame: kept to the middle of the angle, as
  at first, the light of a wall ended at a sharp line). The one ray of Low is aimed the same way into the open sectors of the whole slice
  and stands for all three: the same light over the frames, more grain in a frame, fewer rays. A ray never
  goes where the screen has already found something: stopped there by the same object, it used to close the open
  sky next to it as well (a wall facing a building lost part of the sky above that building's roof). Seen from
  the sun the map is a sheet: a ray is stopped where it goes through the sheet itself (from above: a sunlit surface;
  from below: it came through what casts that shadow), not where it only crosses the side of a shadow in the air,
  where the sheet jumps. A stopped ray closes its sectors: no sky from there, and unseen light (the albedo of the
  object the screen shows at that place or just in front of it, else the zone's) from a surface known to be
  sunlit (its normal from the sheet's slope) or shaded. Used where the map's
  texels are smaller than 0.5 m: near the camera, further out the closer the camera is to the
  ground. A sheet too steep to tell from a jump at the map's resolution does not stop a
  ray (with texels of 0.14 m: level ground and roofs with the sun below about 20 degrees, walls that face a sun
  above about 70): the sky stays open there, as without the option. It knows what casts a shadow into the view, not
  everything around it. No cost on the main thread; GPU: one copy of 2048 x 2048 texels per frame (16 MB) and
  the rays. Direct3D 11.
  Path-traced tests in simulation (`simulazione/luce-rimbalzata/tutto.py`: the ambient light is
  the open sky's alone, not the game's three colours; GTAO on; sun at 35 degrees), without ->
  with the map, whole image / shadows: canopy 0.176 / 0.202 -> 0.172 / 0.201 (the ground under it from 15% to 13%
  too bright), crossroads 0.076 / 0.114 -> 0.067 / 0.099, top view 0.047 / 0.100 -> 0.038 / 0.086, grey boxes 0.086
  / 0.135 -> 0.072 / 0.112 (High; three rays of 6 and of 4 steps: within 0.002 and 0.005 of it; fewer rays that
  keep to fixed directions lose most of the gain). In a dense city (49 blocks, buildings of 9 to 60 m, streets of 10 m) the map counts for
  more: from above 0.196 / 0.273 -> 0.166 / 0.219 (shadows from 12% to 5% too dark), top view 0.194 / 0.276 -> 0.142
  / 0.204, from a street in shadow 0.244 / 0.242 -> 0.230 / 0.230; three rays of 6 steps within 0.003 of High, of
  4 steps within 0.011.
  There about one ray in four really meets something within the radius; the map stops half of those from above and a
  tenth in the street in shadow (it holds only what the sun reaches: a ray that travels in shadow into a shaded wall
  goes on), and hardly ever a ray that is free (0.1%). The rays are the option's GPU cost: 1 + steps places
  looked up each and 6 more wherever one enters or leaves a shadow (13 to 15 per ray at High). Measured in the game (4K, half resolution, 2 directions, three rays of 4
  steps): the trace takes 2.9 ms, plus 1.2 ms per direction for the search on screen and 2.6 ms per direction
  for the rays; a radius of 5 m instead of 35 takes 1.6 ms off the whole trace. What costs is the number of rays. (All the figures of this entry were taken while a ray could lie
  anywhere in its angle; they have not been taken again since the rays are aimed into the open sectors only,
  2026-12-18, nor since they go to the whole radius and one more ray per direction goes below the horizon,
  2026-12-19: on the test bench that made the trace about a quarter heavier.)
  "Debug: show the sun's shadow map as read" draws the map in place of the image: bright where it says sunlight,
  dark where it says shadow and on every face turned away from the sun (they must fall on the game's own), green
  to red with the size of its texels, blue where it is not used.
- Two more debug views. "Debug: show the bounce light only" is the light this effect adds (before the ambient
  occlusion's fine layer darkens it), alone on black and through the tone mapping, which lifts small values: a
  glow that is 1% of the sunlight stands out, and the ambient light the effect takes away is not shown. "Debug: show all the light on a plain grey scene" is what the
  textures are multiplied by (sun, sky, shadows, this effect and, in its "ambient light only" mode, the ambient
  occlusion) on surfaces of one grey: the view to compare with other tools' "lighting only" views.
- Quality: Low 1 direction x 12 steps, Medium 2 x 12 (default), High 4 x 12 (all the steps fall on the image: each side of a
  direction ends at its edge. Until 2026-12-24 there were 16 over a radius as long as the image is high, a third of them outside
  it up close; the figures below are with those). The steps make the accuracy (Medium
  is as close to the path tracer as High, and Low within the grain of one frame); more directions only smooth the
  grain, and so does the accumulation over time: with it Low is Medium with about 40% fewer texture reads in the
  search (a fifth fewer for the whole effect) and more grain while the camera moves and on what has just come into
  view; without it Low's grain stays. In the distance High drops to 2
  directions as well, while the search radius shrinks from a quarter to a tenth of the screen's height (with the
  default 40 m radius under a 45 degree field of view, from about 200 m to 500 m away): half the work beyond
  that, for a grain too fine to see.
- Checked against a path tracer (4 bounces; `simulazione/luce-rimbalzata`), mean log error of the light over the
  image, game alone -> bounce light at High: crossroads from a raised view 0.15 -> 0.10 (also with grey cubes), from
  above 0.12 -> 0.10, a box under a wide canopy seen from 4 m (the third in-game test) 0.32 -> 0.23.
- Limits: a surface off the screen, with no face of its object on it, takes its zone's average albedo, the
  ground under a vault or any other surface facing down (a balcony, a bridge), where it is off the screen, counts as half
  enclosed also in the open (less from 10 m above the camera on, not at all from 20), and a
  hidden side has the colour of the side the screen shows; on a coloured street (2026-12-19, path tracer) walls
  in the shade facing sunlit buildings that are out of view get about two thirds of their bounce light;
  from a low camera something overhead (a canopy, a bridge) is far away on the screen and is found only in part:
  the ground under it stays about 30% too bright (less with "Sun's shadow map"; measured before 2026-12-22, when
  what the search met near the camera counted only up to a few metres);
  glass and other transparent objects are drawn after the light buffer and neither receive nor send bounce light.

## Aerial perspective (Extra tab)

Air and haze between the camera and objects: far away contrast drops and colours shift towards the sky.
Based on Unreal Engine 5's aerial perspective (SkyAtmosphere, Hillaire 2020) and Bruneton 2017, simplified:
single scattering, with ambient light instead of multiple scattering, integrated in closed form.

- Rayleigh: (5.802, 13.558, 33.1) x 1e-6 /m at sea level, 8 km scale height (Hillaire 2020 / UE5).
- Mie: extinction from meteorological visibility (Koschmieder, beta = 3.912 / V), colour from the Angstrom
  exponent (1.3 = continental aerosol), single-scattering albedo 0.9 (0.83-0.95 measured for continental haze),
  Cornette-Shanks phase with g = 0.8 (UE5), 1.2 km scale height (daytime mixed layer).
- Ozone is ignored (it absorbs at 10-40 km altitude).
- Light: the game's sun colour x intensity (x pi, Unity units) and the game's sky/equator ambient colours,
  converted to linear when the game runs in linear colour space.
- Applied like UE5: mean transmittance in alpha + scattered light (Blend One SrcAlpha) at
  CameraEvent.BeforeImageEffects (after water and glass, before bloom and tonemapping), no frame copy.
  The sky itself is not touched, except by the map-edge haze near the horizon (see below).
- UE5's default Mie (scattering 3.996e-6 /m, extinction 4.44e-6 /m, albedo 0.9) is about 217 km of visibility,
  i.e. very clean air; that is why UE has an
  "Aerial Perspective View Distance Scale". Here the main setting is visibility in km.
- Presets: after rain 80 km, clear spring day 35 km (default), light haze 15 km,
  heavy summer haze 6 km, UE5 default ~217 km. Consider turning off the game's 3D fog.
- **Thicker haze at the map edges** (on by default, has its own checkbox): beyond 6000 m from the centre
  (max of |x|, |z|) the haze ramps over 2640 m to 1.5 km of real visibility, with the same colour and light, so the end
  of the map (8640 m) fades into the horizon instead of a wall of fog. It thins with height more slowly than the
  normal haze, so it also covers mountains on the edge. It is also applied to the sky (integrated to infinity
  beyond the band), so the terrain at the edge and the sky just above the horizon get the same haze, with no seam.
- Compared with the game's fog: FogEffect (Render It!'s "Fog": 3D height fog, edge fog, pollution, noise) and
  DayNightFogEffect ("Day/Night fog") use a single colour and an empirical density. Here the colour depends on
  wavelength and sun direction and the density on a real visibility. The game's fog also shows pollution and
  moving noise, which this effect does not.

Sources: Hillaire, "A Scalable and Production Ready Sky and Atmosphere Rendering Technique", EGSR 2020;
Unreal Engine 5 Sky Atmosphere documentation; Bruneton, "Precomputed Atmospheric Scattering" (2017 version);
Koschmieder (visibility); Atmos. Chem. Phys. 16, 4539, 2016 (aerosol optical properties, single-scattering albedo).

## AgX and dithering

- PostProcessing v1 bakes colour grading and its tonemapper into a 32x32x32 log LUT. Render It! Plus serves its
  own copy of the LUT generator (`UnityShader/Assets/RenderItPlus/PPv1/LutGenAgX.shader`, MIT (c) Unity
  Technologies, modified) with an AgX branch placed before PostProcessing's 0-1 curves. Choosing "AgX"
  in Color Grading bakes AgX into the LUT: no per-frame cost. Stored in the profile as `CGAgX`, so
  `CGTonemapper` stays 0-2 and profiles remain readable by the original Render It!.
- AgX: inset matrix, log2 encoding from -12.47 to +4.03 stops, our own sigmoid fitted to Blender's AgX base
  contrast (within 0.01), outset. "AgX exposure" (about -1 EV gives the same
  mid grey as ACES) and "AgX saturation" are in the Extra tab.
- Dithering: PostProcessing v1's own dithering, with 64 noise textures generated by the mod (the originals are
  loaded from Unity Resources, which do not exist in the game). Off by default; check night scenes for grain.
- Uber shader: the original Render It! bundle was built for gamma colour space, while the game is linear. Colour
  grading worked on the scene raised to about 2.2, everything under about 2% of white came out black with every
  tonemapper (None too), and the dithering noise was up to 13/255 in the darks. Render It! Plus serves its own copy
  (`PPv1/UberLinear.shader`, MIT (c) Unity Technologies, modified: colour grading and dithering only; with the
  old FXAA the dithering is still done by that shader of the original bundle). Profiles tuned
  before this fix look brighter in the darks and softer: with AgX start again from shadow lift 0, toe softness 0 and
  exposure 0 to +0.3.

## Physical bloom (Extra tab; on/off also in Post Processing)

Formerly the separate Physical Bloom mod; `Source/Bloom/` and `UnityShader/Assets/RenderItPlus/PhysicalBloom/` are
its module (reference: the Physical Bloom sources and README). It replaces the PostProcessing v1 bloom, which is now
always off: that bloom was additive with a threshold, so its halo was 50-100 times stronger than a real lens's
(simulated lens, mean dE 2.2 against 0.28 for Physical Bloom). The old profile fields stay readable but unused.
On for a new user (`Defaults/PhysicalBloom.xml`); a `PhysicalBloom.xml` from the separate mod keeps its own on/off.

- Every pixel scatters a small fraction of its light (Intensity 0.025, Tail 1 = a real lens's 1/r^2), so only very
  bright sources show a visible halo; highlight expansion gives sun reflections the range the game lacks; diffraction
  spikes only from sun glints on glass, water and metal.
- CommandBuffer on the city camera at BeforeImageEffects: after the aerial perspective, before local exposure (it keeps
  that order by itself). The game's own bloom is turned off while it is on.
- Settings are global (`PhysicalBloom.xml`, not part of the profile), written half a second after the last change;
  "Swap with the other set" keeps an A/B set in `PhysicalBloom-other-set.xml`. The "Everything off" switch includes it.
- "Sun reflections only where the sun reaches" (on by default): by day, highlight expansion and spike sources only as
  far as the sun's shadow mask says sun (a buffer on the sun at AfterScreenspaceMask copies the mask, shader pass 16).
  A sun reflection cannot be in the shade, but some are drawn there (car windows through Real Glass). Fades out with the
  sun between 6 and 2 degrees above the horizon: dusk and night unchanged. Surfaces that do not write depth (glass
  drawn as a transparent layer, water) get the shadow of what is behind them.

## Local exposure (Extra tab)

Tonemapper shoulders flatten bright surfaces: a sunlit plaster facade ends up almost uniform. Local exposure works on
the HDR image before any tonemapper (vanilla, ACES, Neutral or AgX): it pulls large bright areas down as a whole and
keeps the detail on top of them, so the shoulder has less to compress. Mid tones stay where they are.

- Log2 luminance; base = fast guided filter (He & Sun 2015) at about 270 px height, upsampled through its linear
  coefficients, so brightness steps larger than the edge threshold (sun/shade, building/sky) stay sharp: no halos.
- Pivot = time-smoothed mean log luminance of the frame (1x1 mip of the low-resolution level).
- Base above average + start is compressed by "Highlight contrast" with a soft knee; optional shadow compression.
  Detail (pixel minus base) is kept, or amplified with "Detail strength". Colour is scaled as a whole (hue kept).
- CommandBuffer at CameraEvent.BeforeImageEffects, kept after the aerial perspective. Cost: one frame copy and a few
  passes at low resolution. Off = detached.
- "Weaker up close (street view)", off by default: the highlight contrast blends (smoothstep on eye depth) from
  "Highlight contrast up close" (0.85, up to 100 m) to "Highlight contrast" (from 500 m). A sunlit wall right in front
  of the viewer stays a little dazzling, the city seen from the air is pulled down in full. Reads the depth texture
  only when on.
- Debug views: split screen, and a change map (grey = unchanged, darker = pulled down).
- Bright skies are pulled down too (as in UE5). Physical Bloom runs before it, so it sees the highlights unchanged.

## Sun sheen on asphalt roads (Extra tab, a test, off by default)

The specular maps of nearly all roads are black, so the game shows no sun on dry asphalt at all. This adds the sun's
reflection of a rough dielectric (4% head-on) to the finished picture, on asphalt, in direct sun only.

- Roughness 0.8 at full strength is measured dry asphalt: fitted to the standard reflection table of street lighting (class
  C2) and to the mean of 46 Finnish roads. Those are seen from 1 degree above the road; from above it is an extrapolation.
- What such a lobe gives away from the sun is left out (the textures already contain it), so the road changes mostly when
  you look towards the sun; from the side it changes only with a low sun, as real roads do. "Softer with a low sun" (0 = as measured) holds back the strongest of it.
- "Wheel tracks and patches": wheels polish the asphalt. Measured on city asphalt 6 to 8 years old, the tracks reflect up to
  32% more than the middle of the lane and 62% more than the kerb (Sustainability 15, 16784, 2023). The tracks run in the
  lanes of each road and fade before crossings. Both come from two grey pictures, `RoadPictures\lane.png` (one lane, 3 x 32 m)
  and `asphalt.png` (32 x 32 m, laid over the map); what is not in the measures is invented. "Open the folder of your
  pictures" makes copies to paint again in `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\RenderItPlus-RoadPictures`: they are
  used instead of the mod's, and "Reload the pictures" shows a change at once (see the README.txt there).
- "Cracks, repairs and stains": the sheen follows the colour of the road as drawn, theme texture, decals and markings
  included, relative to its mean within about 2 m, so dark marks keep their contrast. An assumption, not a measure: a colour
  does not tell a crack from oil. Lines thinner than two pixels follow it less.
- Asphalt is where a road has lanes for cars, planes or bicycles: not terrain, sidewalks, medians, gravel roads, rails or
  hedges. Known limits: the rounded corners of crossings and the round end of a dead-end street get none.
- Also the asphalt of Ploppable Asphalt, placed as props or made into Procedural Objects: plain, without wheel tracks, except
  where it lies over a road, whose tracks it then shows. Not what is part of a building, not asphalt decals. Not its pavement,
  gravel and grass, except where they lie over the asphalt of a road or less than about 15 cm (more from far away) above
  such asphalt.
- It fades out as the ground gets wet, when the game draws its own highlight. On winter maps a road under snow gets none.
- GPU: copies of the sun's shadow mask and of the normals, an 8-bit mark of the depth, a mask drawn with boxes along the roads
  and the faces of the asphalt laid by hand,
  the colour of the asphalt at half size and one full-screen pass; 8 bytes of video memory for each rendered pixel (66 MB at
  4K, 270 MB at factor 2), plus the boxes, about 30 to 100 MB in a city of 36,000 segments. Off: nothing. At night,
  and while everything is switched off for a comparison, only the boxes, the faces and the two pictures (about 6 MB) stay in memory.
- `Extras/GroundSheen.cs`, `GroundSheenNets.cs`, `GroundSheenSlabs.cs`, `GroundSheenPictures.cs`, `GroundSheen.shader`.

## Physical lighting (Extra tab, off by default)

Replaces Unity's lighting pass (`PhysicalLight.shader`): the sun's highlight becomes GGX with Fresnel, its energy kept, the sun a
0.53 degree disc, and fine normal-map detail does not sparkle. The matt light and the assets' normal maps are the game's.
- The game gives the pass no roughness for each material, so buildings, props and vehicles share one; the specular map of an asset
  only sets how strong its highlight is: on a black one nothing changes, and most roads and buildings have it black.
- Roads and terrain have their own roughness, by the game's own stencil mark as the frame before left it (`GroundMask.shader`). On wet
  ground it goes down to 0.35. Not with dynamic resolution while the game's toolbar is visible: then they share the first one.
- It steps aside if another mod replaces the same pass (Light and Shade). Off: nothing.

## Sun step (Extra tab, "Sun shadow stability")

The game recomputes the sun rotation every frame (0.01-0.03 degrees per second even with the cycle stopped):
the shadow-map grid slides over the city and shadow edges flicker. The sun is held until it has moved by at least
the step (0.05 degrees by default, also in a `RenderItPlusConfig.xml` saved before the option was written; 0 = off,
the game's flickering); the shadow bias the game recomputes from the sun height is held too
(a large change, such as from the profile, applies at once). Postfix on `DayNightProperties.UpdateLighting`
(priority Last) + LateUpdate. Note: in Unity 5.x `Quaternion ==` has a ~0.16 degree tolerance and
`Quaternion.Angle` cannot resolve less than ~0.06 degrees, so the forward/up vectors are compared instead.

## Sky (Extra tab)

Physical sky colour (on by default): the game's sky shader (Hidden/DayNight/Skybox) computes a single-scattering sky
x per channel, then writes (1 - exp(-x))^2, a tone curve applied to each channel on its own: with the usual exposure
blue and then green flatten out first, so near the horizon the sky turns a washed-out cyan white (grey-cyan once
darkened by Sky only brightness or Local exposure) and high up the square makes it deeper than its light. With the
option on, pass 2 of AerialPerspective.shader multiplies the sky pixels by x / 3 divided by that curve, computed from
the view direction and the game's own sky globals (_BetaR, _BetaM, _MieConst, _MiePhase_g, _SunDir, _SkyMultiplier,
night colours, _ColorCorrection): linear light in the ratios of the game's scattering, about as bright as before
(within +-15% from 1 to 80 degrees), tone mapped once by AgX. A multiplier, so clouds, sun and moon keep their place.
By day only (faded out with DayTime); reflections on water and glass keep the game's sky. The log line "Physical
sky colour: game sky tonemapping ..." says which variant of the game's shader runs (it was transcribed from the one
drawn with tonemapping False).

Sky tint (R/G/B): the map theme's `DayNightProperties.m_SkyTint`, as Theme Mixer shows it. In the game it is not a
colour filter: it shifts each channel's wavelength, effective = wavelength + 150 nm - 300 nm x tint (0.5 = no
shift), and through it the Rayleigh/Mie colours and the ambient colours. The sliders show that effective wavelength
in brackets (Blue depth and Horizon warmth show the same one). Saved per profile; the haze presets set 0.5 (the
wavelengths are then the real ones), "Vanilla (game)" restores the theme's.

The R/G/B "Wave Length" values are the wavelengths of the sky scattering model: a channel's scattering grows as
1/wavelength^4, so shortening blue by 10 nm gives about +10% blue in the sky. The original sliders went from 0 to
1000 nm in steps of 10: most of the range was outside the visible spectrum and one step was already too much.
They now go from 380 to 780 nm in steps of 1, and the Extra tab adds:
- presets (offsets from vanilla, starting points to tune): clear spring at 10-11 am, after rain,
  sunrise, early morning, afternoon, sunset, heavy summer haze;
- simple controls: blue depth, horizon warmth, haze (Mie), air density (Rayleigh), sky brightness.
  They write into the active profile (saved with the profiles).

## SMAA (Anti-aliasing panel)

"SMAA (Render It! Plus)" in the profile's anti-aliasing menu: SMAA 1x, "Ultra" quality, as the last image effect
of the city camera (after PostProcessing v1: tonemapping, colour grading). Purely spatial: no jitter and no history,
so it adds no shimmer or ghosting, and it blends only along the edges it finds, so textures stay sharper than with
FXAA. Weight calculation and blending are the original SMAA (`UnityShader/Assets/RenderItPlus/SMAA/SMAA.cginc` =
`SMAA.hlsl` by Jimenez et al., MIT, unchanged); edge detection is in `SMAA.shader` (colour edges compared in a
gamma-like space, with depth predication computed from the game's depth). Presets Sharp, Balanced and
Smooth, or Custom with sliders for threshold, search steps, diagonal steps, corner rounding, depth threshold,
predication scale and strength. With predication the threshold used away from geometry edges is the slider value
times Predication Scale. SMAA uses two extra 8-bit targets at render size (about 200 MB at dynamic resolution factor
2 in 4K). If the shader bundle is missing, SMAA and FXAA Plus fall back to the game's anti-aliasing.
A replacement for the earlier "TAA Plus" experiment, which shimmered at the low frame rates of large cities.

## FXAA Plus (Anti-aliasing panel)

"FXAA Plus (Render It! Plus)" in the anti-aliasing menu: the FXAA of PostProcessing v1 (FXAA 3.11, quality preset 39)
as the last image effect, with a luma from all three colour channels instead of green only, and a sub-pixel blur that
changes with the distance (little near the camera, full on thin distant detail such as trees; the distance range follows
the pixel footprint). Two menus: Quality (edge thresholds, the five levels of the PPv1 FXAA, default Extreme Quality) and
Sharpness (Sharp, Balanced, Soft, Uniform = like the PPv1 FXAA).

## Dynamic resolution and ReShade

The city camera renders into its own texture (16-bit float colour like Lumina, with an 8-bit option to test;
24-bit depth) and an empty camera copies it to the screen right after, before the UI. The scene therefore has its own
depth buffer, which ReShade finds without "Copy depth buffer before clear operations".

At **factor 1** and 1 row per pixel the cost is one full-screen copy per frame (a fraction of a millisecond) and about 100 MB of VRAM
at 4K in 16-bit (66 MB in 8-bit). Compared with Lumina's DR at 1: no second "half" buffer and no manual rendering
from another camera; the city camera stays `Camera.main` (mouse and tools unaffected).

Factor 0.5 to 4 (like Lumina): below 1 fewer pixels, above 1 supersampling. The image is brought to the screen's size
with a cubic filter (Sharp, Balanced, Soft), or with "Bilinear (old)": successive halvings, then a bilinear step.

**Video memory**: each rendered pixel takes about 210 bytes over all the full-size buffers (the game's, the effects', Real
Glass's; measured in game), or about 150 with **"Real Glass reflections at screen size"** (on by default, shown when Real Glass
& Water is enabled): the reflections in the glass and in the water are then computed at the screen's size, with about the
detail and the steadiness they have without dynamic resolution. Untick it if distant windows less than a pixel tall flicker.
What does not fit with the city goes to RAM and the game falls to a few FPS, so factor and rows are lowered until these buffers
take no more than 53% of the GPU's memory, but never below the screen's size. A large city may leave less than that, above
all on 6 and 8 GB cards: lower the factor or the rows if the FPS collapse. Estimates at 4K:

| | Option on | Option off |
|---|---|---|
| Memory added, 2 rows | 1.2 GB | 1.6 GB |
| Memory added, 3 rows | 2.3 GB | 3.2 GB |
| Memory added, factor 1.5 | 1.4 GB | 2.0 GB |
| Memory added, factor 1.5 with 2 rows | 4.1 GB | 5.7 GB |
| Memory added, factor 2 | 3.5 GB | 4.9 GB |
| Largest factor on a 12 GB card, 1 / 2 / 3 / 4 rows | 2.2 / 1.55 / 1.25 / 1.1 | 1.95 / 1.35 / 1.1 / not allowed |

For horizontal lines the rows are the better use of the memory: factor 1 with 3 rows is as steady as factor 1.5 with 2, with
2/3 of the pixels.

**Rows per pixel** (1 = off, 2, 3, 4), multiplied by the factor (keep it at 1): more rows of pixels, same columns. Lines thinner than a pixel
flicker while the camera moves because the rows of pixels hit or miss them, and in this game most of them are almost
horizontal (cornices, beams, railings, far roads): for those the columns are wasted pixels. Simulated on sunlit strips a
third of a pixel tall, flicker that the true image does not have: 0.081 with FXAA Plus alone, 0.047 at factor 2, 0.035
with 3 rows (3/4 of the pixels of factor 2), 0.032 with 4 rows (as many pixels). Keep FXAA Plus or
SMAA on: the FXAA of PostProcessing and the game's own do not know the rows and smooth vertical lines less (from
factor 2 also untick "No antialiasing at factor 2 or more"). Vertical lines do not gain. Every
effect of this mod takes the shape of the pixels into account; the bloom, depth of field and tilt-shift of the game and
of PostProcessing do not (squashed: use Physical Bloom), and those of other mods may not. Intersection Marking Tool's paint
is given the true shape of the picture while it draws, or it would be cut to pieces. ReShade may need the aspect
ratio check of its depth detection off.

16-bit is the default because the city camera is HDR: with a target of the same format Unity can render the scene
straight into it, and so into its depth. With an 8-bit target Unity may go through a temporary HDR buffer and the
dedicated depth would stay empty. Final quality is the same (the image is already tonemapped); the 8-bit option is
only there to test whether ReShade still finds the depth, saving bandwidth.
With a factor or rows other than 1 `Camera.main` is the empty camera. The game's code that looks there for something of the
city camera (LUT choice, cinematic camera, following a stop or a vehicle of a line) is patched to find the right one, the
underground view is placed by the screen's size, and the game's own antialiasing works on all the rendered pixels.
Known limit: the thumbnail saved with the city then has a black strip at the bottom.

## Intersection Marking Tool's paint (no option)

Intersection Marking Tool draws its lines, crosswalks and fillers with shaders of its own, built for the gamma colour space
while the game works in linear: they get too little ambient light by day (orange patches under shoes and cars, where
occlusion takes away more than the paint was given) and too much by night. While the city camera draws, their materials read
a copy of the light buffer with the missing part added, so the paint takes the same light as the asphalt around it. None of
that mod's files is changed. Cost: one full-screen copy on the GPU, only when that mod is in use; the image effects reuse its
video memory. Made for version 1.15. "Everything off" (Alt+Shift+R) shows the paint as that mod draws it.

## Building (on Windows, with the game closed)

The project follows the setup of algernon's mods (https://github.com/algernon-A/EightyOne2): `RenderItPlus.sln`
with `Directory.Build.props`, `Directory.Build.targets`, `NuGet.Config`, `stylecop.json` and `GlobalSuppressions.cs`
next to it. It is compiled against the game's own libraries (`Cities_Data\Managed`, mscorlib 2.0 included), with
CitiesHarmony.API and StyleCop.Analyzers from NuGet.

Needs: Cities: Skylines, and the original Render It! **subscribed** on the Workshop (ID 1794015399, it can stay disabled):
`PostProcessing.dll`, `YamlDotNet.dll` and the shader bundles `Resources/Shaders/<platform>/renderit` come from it.
The two shader bundles of this mod are prebuilt in `Bundles` (`gtao.bundle`, `renderitplus.bundle`). Only when a shader
changes, rebuild them with Unity 5.6.7f1 (the game's version) and copy them into `Bundles`: open the folder `UnityShader`
as a project and choose Assets > Build Render It Plus bundle (Windows); open the folder `GTAO-shader` as a project and choose
Assets > Build GTAO bundle (Windows). Each file is written to the project's `BundleOutput`. The mod checks that GTAO and
Bounce light match their shaders: with a bundle of another version the effect stays off and the log says so.

Build: open `RenderItPlus.sln` in Visual Studio and build (Debug and Release are both optimized), or

```
dotnet build RenderItPlus.sln -c Release
```

The installable mod is `ModOutput\RenderItPlus` next to the solution: copy that folder, with the game closed, into
`%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\`. `-p:Deploy=true` copies it there directly.
Steam elsewhere than `C:\Program Files (x86)\Steam`: set `SteamPath` in `Directory.Build.props`, or pass
`-p:SteamPath=...` (also `-p:GamePath=...`, `-p:WorkshopPath=...`, `-p:RenderItWorkshop=...`).

The installed folder holds the licences, `RoadPictures`, `RenderItPlus.dll`, `CitiesHarmony.API.dll` (not `CitiesHarmony.Harmony.dll`: the Workshop mod
"Harmony" provides it), `PostProcessing.dll`, `YamlDotNet.dll`, the two bundles, `Resources` and `Defaults` (the author's
settings for a first installation: profile "2027 default"; see `Defaults\README.txt`).

## Licences

- Render It! and Play It!: MIT, (c) keallu: `LICENSE-RenderIt.txt`, `LICENSE-PlayIt.txt`
- Unity Post-processing Stack v1 (PostProcessing.dll and shaders, and the modified LUT generator with its includes in
  `UnityShader/Assets/RenderItPlus/PPv1/`): MIT, (c) Unity Technologies: `LICENSE-PostProcessing.txt`
- `PhysicalLight.shader` and `SunShadows.shader`, based on Unity's built-in shaders: MIT, (c) Unity Technologies:
  `LICENSE-Unity-builtin-shaders.txt`
- FXAA 3.11 by Timothy Lottes, NVIDIA (`UnityShader/Assets/RenderItPlus/FXAAPlus/FXAA3.cginc`, the copy distributed with
  PostProcessing v1, modified: luma reads and end-of-edge reference), with NVIDIA's notice in the file and in `LICENSE-FXAA.txt`
- ACES (`UnityShader/Assets/RenderItPlus/PPv1/ACES.cginc`, from PostProcessing v1): (c) 2015 Academy of Motion Picture Arts
  and Sciences: `LICENSE-ACES.txt`
- YamlDotNet: MIT, (c) Antoine Aubry and contributors: `LICENSE-YamlDotNet.txt`
- CitiesHarmony.API (NuGet package, needs the Harmony mod from the Workshop): MIT, (c) 2020 boformer:
  `LICENSE-CitiesHarmony.txt`
- SMAA (`UnityShader/Assets/RenderItPlus/SMAA/SMAA.cginc` and the lookup textures `Source/SMAA/*.bytes`): MIT,
  (c) 2013 Jorge Jimenez, Jose I. Echevarria, Belen Masia, Fernando Navarro, Diego Gutierrez: `LICENSE-SMAA.txt`
- Sun sheen on asphalt roads: idea from Light and Shade, MIT, (c) 2026 ant8163:
  `LICENSE-LightAndShade.txt`
- Everything else (GTAO, contact shadows, aerial perspective, local exposure, the SMAA edge detection and component, FXAA Plus, sun step, cubemap replacer, dynamic resolution and
  the changes to Render It!): written for this project, MIT: `LICENSE`. No other third-party shader code is included.
