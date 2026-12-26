Default settings shipped with Render It! Plus (copied by the build to Mods\RenderItPlus\Defaults).
A new user gets these files only where his own file does not exist yet (Source/ShippedDefaults.cs): an existing
settings file is never read, changed or replaced. To start again from these defaults, delete (game closed)
RenderItPlusConfig.xml in the game folder and GTAO.xml, LocalClarity.xml, PhysicalBloom.xml in
%LOCALAPPDATA%\Colossal Order\Cities_Skylines.

Current files: the author's settings of 2026-12-26.
  RenderItPlusConfig.xml  from the game folder: one profile, "2027 default" (a copy of the author's active profile
                          "2027"), active, and all the options (Extra tab included)
  GTAO.xml, LocalClarity.xml, PhysicalBloom.xml  from %LOCALAPPDATA%\Colossal Order\Cities_Skylines, as they are

Set back to neutral in RenderItPlusConfig.xml (do the same when the files are taken again):
  panel and button positions 0; game speed 1, day/night speed 0, time of day -1 (the game's own);
  dynamic resolution rows 1; the sun's sheen on roads off (GroundSheenEnabled); HiddenPriorityNotice removed;
  BounceLightUnknown removed (no longer an option). Already neutral in the author's file and to be kept so:
  dynamic resolution off / factor 1, keymappings off, debug views off (LocalExposureView 0, every ...Debug false or 0),
  SunStepDegrees 0.05 (builds of 13-15 Dec wrote 0 for a new configuration), profile names without a Steam name
  (the panel's New button puts it in the name).
Cubemap "industrialsunset" is kept: without its pack the mod uses the game's cubemap (CubemapReplacer).
