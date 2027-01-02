using System.Text.Json;
using System.Text.Json.Serialization;
using Scoreboard.Core;
using CoreTests;

// Keep the suite's default paths (sports.json, scorebug.json, autosaves) in a throwaway folder.
var appDataPath=Path.Combine(Path.GetTempPath(),$"core-appdata-{Guid.NewGuid():N}");
AppPaths.UseRoot(appDataPath);
AppDomain.CurrentDomain.ProcessExit+=(_,_)=>{try{Directory.Delete(appDataPath,true);}catch{}};
static void Check(bool condition,string message){if(!condition)throw new Exception("FAIL: "+message);Console.WriteLine("PASS: "+message);}
var engine=new GameEngine();
Check(SportDefinition.BuiltIns.Select(x=>x.Id).Distinct().Count()>=9,"all built-in sports have unique identifiers");
// Every sport the operator expects by name is present, plus a blank "Custom" starting point.
foreach(var sport in new[]{"football","baseball","basketball","cricket","hockey","lacrosse","rugby","soccer","tennis","volleyball","wrestling","australian-football","generic"})
    Check(SportDefinition.BuiltIns.Any(s=>s.Id==sport),$"the {sport} sport profile is built in");
Check(SportDefinition.BuiltIns.Last().Name=="Custom"&&SportDefinition.BuiltIns.Last().Id=="generic","the last built-in profile is the editable Custom preset");
// The American preset keeps its own scoring buttons: touchdown, extra point and two-point.
var americanPreset=SportDefinition.BuiltIns.Single(s=>s.Id=="football");
var australianPreset=SportDefinition.BuiltIns.Single(s=>s.Id=="australian-football");
Check(americanPreset.ScoringOptions.SequenceEqual([1,2,3,6,7,8]),"American football offers its own scoring buttons (1, 2, 3, 6, 7, 8)");
Check(australianPreset.ScoringOptions.SequenceEqual([1,6])&&australianPreset.Timeouts==0&&australianPreset.PeriodSeconds==1200,"Australian football keeps goal and behind scoring, no timeouts and 20-minute quarters");
Check(SportDefinition.BuiltIns.All(s=>s.Periods>=1&&s.ScoringOptions.Length>0&&s.Timeouts>=0),"every built-in sport has playable period and scoring settings");
engine.NewGame("basketball"); engine.SetTeams("Eagles","Tigers");
engine.Score(true,3); engine.Score(false,2);
Check(engine.State.HomeScore==3&&engine.State.AwayScore==2,"home and away scoring operations");
Check(engine.Undo()&&engine.State.AwayScore==0,"undo reverses last scoring action");
engine.SetClock(3); engine.State.ClockRunning=true; Thread.Sleep(1200); engine.Tick();
Check(engine.State.ClockSeconds<=2&&engine.State.ClockSeconds>=1,"countdown clock uses elapsed monotonic time");
engine.State.ClockRunning=false; engine.SetClock(0); engine.State.ClockRunning=true; Thread.Sleep(1100); engine.Tick();
Check(engine.State.ClockSeconds==0&&!engine.State.ClockRunning,"clock stops safely at zero");
engine.NextPeriod(); Check(engine.State.Period==2&&engine.State.ClockSeconds==720,"period transition restores sport clock preset");
var file=Path.Combine(Path.GetTempPath(),$"scoreboard-{Guid.NewGuid():N}.scoreboard"); engine.Save(file); var other=new GameEngine(); other.Load(file);
Check(other.State.HomeTeam=="Eagles"&&other.State.Period==2&&other.State.Events.Count>0,"portable project saves game, teams, and event history"); File.Delete(file);
Check(GameFiles.SuggestedFileName("Friday Night")=="Friday Night.spg"&&GameFiles.SuggestedFileName("")=="Untitled.spg"&&GameFiles.SuggestedFileName("A/B:C")=="A-B-C.spg","a game is offered for saving under its own name, or Untitled.spg when unnamed");
var multiviewPath=Path.Combine(Path.GetTempPath(),$"wall-{Guid.NewGuid():N}.spml");
try
{
    var wall=new MultiviewLayoutDocument{Name="Friday wall",Tiles=[new MultiviewLayoutTile{Source="preview",DisplayId="d1",DisplayName="Program",LayoutId="l1",LayoutName="Lower third"},new MultiviewLayoutTile{Source="camera",CameraIndex=3,CameraName="Sideline"}]};
    MultiviewLayoutFiles.Save(multiviewPath,wall);
    var wallAgain=MultiviewLayoutFiles.Load(multiviewPath);
    Check(wallAgain is not null&&wallAgain.Tiles.Count==2&&wallAgain.Tiles[0].LayoutName=="Lower third"&&wallAgain.Tiles[1].CameraName=="Sideline","multiview layouts round-trip through .spml with their displays, layouts and cameras");
    var borderPhoto=Path.Combine(Path.GetTempPath(),"wall-photo.jpg");
    var borderWall=new MultiviewLayoutDocument{Name="Border wall",BorderThickness=12,BorderColor="#112233",BorderImagePath=borderPhoto,Tiles=[new MultiviewLayoutTile{Source="preview",DisplayId="d1"}]};
    MultiviewLayoutFiles.Save(multiviewPath,borderWall);
    var borderAgain=MultiviewLayoutFiles.Load(multiviewPath);
    Check(borderAgain is not null&&borderAgain.BorderThickness==12&&borderAgain.BorderColor=="#112233"&&borderAgain.BorderImagePath==borderPhoto,"multiview layouts round-trip border thickness, colour and photo through .spml");
    var textWall=new MultiviewLayoutDocument{Name="Text wall",Columns=4,LabelFont="Impact",LabelSize=30,LabelPosition="OutsideTopCenter",Tiles=[new MultiviewLayoutTile{Source="text",Size=2,Name="Sponsor",Text="SCORE",TextColor="#FFCC00",TextSize=42,TextBold=true,TextBackground="#112233",TextFont="Segoe UI",TextBottom=true},new MultiviewLayoutTile{Source="preview",Size=1,DisplayId="d1",Name="Program"},new MultiviewLayoutTile{Source="text",TextTimecode=true,TextTimecodeFormat="twelveSeconds"},new MultiviewLayoutTile{Source="replay-d",ShowTimecode=true,TextTimecodeFormat=" seconds "}]};
    MultiviewLayoutFiles.Save(multiviewPath,textWall);
    var textWallAgain=MultiviewLayoutFiles.Load(multiviewPath);
    Check(textWallAgain is not null&&textWallAgain.LabelFont=="Impact"&&textWallAgain.LabelSize==30&&textWallAgain.LabelPosition=="OutsideTopCenter"&&textWallAgain.Tiles[0].Name=="Sponsor"&&textWallAgain.Tiles[1].Name=="Program","multiview layouts round-trip the name-label font, size, position and each tile's custom name through .spml");
    Check(textWallAgain is not null&&textWallAgain.Columns==4&&textWallAgain.Tiles.Count==4&&textWallAgain.Tiles[0].Size==2&&textWallAgain.Tiles[0].Text=="SCORE"&&textWallAgain.Tiles[0].TextColor=="#FFCC00"&&textWallAgain.Tiles[0].TextSize==42&&textWallAgain.Tiles[0].TextBold&&textWallAgain.Tiles[0].TextBackground=="#112233"&&textWallAgain.Tiles[0].TextFont=="Segoe UI"&&textWallAgain.Tiles[0].TextBottom&&textWallAgain.Tiles[1].Size==1,"multiview layouts round-trip text tiles, every tile size and the wall columns through .spml");
    Check(textWallAgain is not null&&textWallAgain.Tiles[2].TextTimecode&&textWallAgain.Tiles[2].TextTimecodeFormat=="TwelveSeconds"&&textWallAgain.Tiles[3].Source=="replay-d"&&textWallAgain.Tiles[3].ShowTimecode&&textWallAgain.Tiles[3].TextTimecodeFormat=="Seconds","multiview layouts round-trip timecode text tiles and replay fill timecode settings through .spml");
    var replayTextWall=new MultiviewLayoutDocument{Name="Replay timecode text",Tiles=[new MultiviewLayoutTile{Source="text",TextTimecode=true,TextTimecodeFormat="Seconds",TextReplayFill=7},new MultiviewLayoutTile{Source="text",TextTimecode=true,TextReplayFill=99}]};
    MultiviewLayoutFiles.Save(multiviewPath,replayTextWall);
    var replayTextAgain=MultiviewLayoutFiles.Load(multiviewPath);
    Check(replayTextAgain is not null&&replayTextAgain.Tiles[0].TextReplayFill==7&&replayTextAgain.Tiles[1].TextReplayFill==-1,"multiview layouts round-trip a text tile's chosen replay fill and reset an invalid fill to the live clock");
    var fillBackdrop=Path.Combine(Path.GetTempPath(),"wall-fill.png");
    var fillWall=new MultiviewLayoutDocument{Name="Fill wall",Tiles=[new MultiviewLayoutTile{Source="blank",FillColor="#112233",FillImage=fillBackdrop},new MultiviewLayoutTile{Source="replay-a",FillColor="#AABBCC",FillImage=fillBackdrop}]};
    MultiviewLayoutFiles.Save(multiviewPath,fillWall);
    var fillAgain=MultiviewLayoutFiles.Load(multiviewPath);
    Check(fillAgain is not null&&fillAgain.Tiles.Count==2&&fillAgain.Tiles[0].Source=="blank"&&fillAgain.Tiles[0].FillColor=="#112233"&&fillAgain.Tiles[0].FillImage==fillBackdrop&&fillAgain.Tiles[1].FillColor=="#AABBCC"&&fillAgain.Tiles[1].FillImage==fillBackdrop,"multiview layouts round-trip custom spacer/fill colours and images through .spml");
    var talkbackExchange=new CollaborationExchange{TalkbackDevices=new string('x',40000)};
    talkbackExchange.Normalize();
    Check(talkbackExchange.TalkbackDevices.Length==32768,"a Work Together exchange carries and caps remote talkback device lists");
    File.WriteAllText(multiviewPath,"not a layout");
    Check(MultiviewLayoutFiles.Load(multiviewPath) is null,"a foreign file is rejected instead of replacing the wall");
}
finally{if(File.Exists(multiviewPath))File.Delete(multiviewPath);}
// A new console field must not be forgotten by the save. This checks every writable GameState
// property, not just the values the rest of the suite happens to set, and confirms it reads back.
var gameShapePath=Path.Combine(Path.GetTempPath(),$"game-shape-{Guid.NewGuid():N}.spg");
try
{
    var shapeState=new GameState();
    var shapeJson=GameFiles.Serialize(shapeState,null);
    File.WriteAllText(gameShapePath,shapeJson);
    using var shapeDocument=JsonDocument.Parse(shapeJson);
    var writtenFields=shapeDocument.RootElement.EnumerateObject().Select(property=>property.Name)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    var gameFields=typeof(GameState).GetProperties()
        .Where(property=>property.CanRead&&property.CanWrite)
        .Where(property=>property.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute),true).Length==0)
        .ToArray();
    var missingFields=gameFields.Where(property=>!writtenFields.Contains(property.Name)).Select(property=>property.Name).ToArray();
    Check(missingFields.Length==0,$"every writable game field is written to a .spg file ({gameFields.Length} fields checked"
        +(missingFields.Length==0?")":$"; missing: {string.Join(", ",missingFields)})"));
    var (shapeLoaded,_)=GameFiles.Read(gameShapePath);
    var lostFields=gameFields.Where(property=>
        JsonSerializer.Serialize(property.GetValue(shapeState))!=JsonSerializer.Serialize(property.GetValue(shapeLoaded)))
        .Select(property=>property.Name).ToArray();
    Check(lostFields.Length==0,$"every writable game field reads back from a .spg file"
        +(lostFields.Length==0?"":$" (lost: {string.Join(", ",lostFields)})"));
}
finally { if(File.Exists(gameShapePath))File.Delete(gameShapePath); }
// A .spv is the venue control document: every device, fixture, cue, moment, zone, board and the
// timecode, integration, priority and broadcast settings have to survive the round trip.
var venueSpvPath=Path.Combine(Path.GetTempPath(),$"venue-{Guid.NewGuid():N}.spv");
try
{
    var venueShop=new VenueState();
    venueShop.Devices.Add(new VenueDevice{Name="Console",Protocol=ControlProtocol.ArtNet,Address="10.0.0.9",Port=6454});
    venueShop.Fixtures.Add(new LightingFixture{Name="Key light",Universe=2,StartChannel=11});
    venueShop.LightingCues.Add(new LightingCue{Name="House down"});
    venueShop.AudioCues.Add(new AudioSceneCue{Name="Walk on",MediaPath="walk.mp3"});
    venueShop.Moments.Add(new VenueMoment{Name="Kick-off"});
    venueShop.Zones.Add(new VenueZone{Name="North stand"});
    venueShop.Wayfinding.Add(new WayfindingBoard{Name="Gate 4",Direction="North",Minutes=6});
    venueShop.Playlists.Add(new VenuePlaylist{Name="Pre-game"});
    venueShop.Schedules.Add(new VenueSchedule{Name="Open doors"});
    venueShop.Channels.Add(new VenueChannel{Name="Main"});
    venueShop.Sponsors.Add(new VenueSponsor{Name="Sponsor"});
    venueShop.SyncGroups.Add(new SyncGroup{Name="Wall"});
    venueShop.Nodes.Add(new DisplayNode{Name="Node 1",Address="127.0.0.1"});
    venueShop.LayoutColors["layout-1"]="#FF38D7A3";
    venueShop.Timecode.Fps=30;
    venueShop.Timecode.Source=TimecodeSource.Mtc;
    venueShop.Timecode.Enabled=true;
    venueShop.Integrations.Port=8799;
    venueShop.Priority.Level=VenuePriority.Takeover;
    venueShop.Emergency.Name="Fire";
    var venueExporter=new VenueStore(Path.Combine(Path.GetTempPath(),$"venue-source-{Guid.NewGuid():N}.json"));
    venueExporter.Replace(venueShop);
    venueExporter.ExportTo(venueSpvPath);
    var venueImporter=new VenueStore(Path.Combine(Path.GetTempPath(),$"venue-target-{Guid.NewGuid():N}.json"));
    Check(venueImporter.ImportFrom(venueSpvPath),"a venue settings file imports into a fresh desk");
    var venueFields=typeof(VenueState).GetProperties()
        .Where(property=>property.CanRead&&property.CanWrite)
        .ToArray();
    var lostVenueFields=venueFields.Where(property=>
        JsonSerializer.Serialize(property.GetValue(venueShop))!=JsonSerializer.Serialize(property.GetValue(venueImporter.State)))
        .Select(property=>property.Name).ToArray();
    Check(lostVenueFields.Length==0,$"every venue field survives a .spv export and import ({venueFields.Length} fields checked"
        +(lostVenueFields.Length==0?")":$"; lost: {string.Join(", ",lostVenueFields)})"));
    Check(venueImporter.State.Devices.Count==1&&venueImporter.State.Devices[0].Port==6454
        &&venueImporter.State.Timecode.Source==TimecodeSource.Mtc
        &&venueImporter.State.Timecode.Fps==30&&venueImporter.State.Integrations.Port==8799,
        "the .spv carries the venue control desk: devices, timecode and integrations");
}
finally { if(File.Exists(venueSpvPath))File.Delete(venueSpvPath); }
// The venue is part of the show, so it travels in the .spg: devices, fixtures, light and sound
// cues, moments, zones, wayfinding boards, timecode and integrations all come back with the game.
var venueShapePath=Path.Combine(Path.GetTempPath(),$"venue-shape-{Guid.NewGuid():N}.spg");
try
{
    var venueEngine=new GameEngine();
    venueEngine.NewGame("football");
    var venue=new VenueState();
    venue.Devices.Add(new VenueDevice{Name="Console",Protocol=ControlProtocol.ArtNet,Address="10.0.0.9",Port=6454});
    venue.Fixtures.Add(new LightingFixture{Name="Key light",Universe=2,StartChannel=11});
    venue.LightingCues.Add(new LightingCue{Name="House down"});
    venue.AudioCues.Add(new AudioSceneCue{Name="Walk on"});
    venue.Moments.Add(new VenueMoment{Name="Kick-off"});
    venue.Zones.Add(new VenueZone{Name="North stand"});
    venue.Wayfinding.Add(new WayfindingBoard{Name="Gate 4",Direction="North",Minutes=6});
    venue.Timecode.Fps=30;
    venue.Integrations.Port=8799;
    venueEngine.Save(venueShapePath,null,venue);
    var (venueGame,venueDesign)=GameFiles.Read(venueShapePath);
    var carriedVenue=GameFiles.ReadVenue(venueShapePath);
    Check(venueGame.SportId=="football"&&venueDesign is null,"a .spg written with a venue still reads its game half");
    Check(carriedVenue is not null
        &&carriedVenue.Devices.Count==1&&carriedVenue.Devices[0].Name=="Console"&&carriedVenue.Devices[0].Port==6454
        &&carriedVenue.Fixtures.Count==1&&carriedVenue.Fixtures[0].StartChannel==11
        &&carriedVenue.LightingCues.Count==1&&carriedVenue.AudioCues.Count==1
        &&carriedVenue.Moments.Count==1&&carriedVenue.Zones.Count==1&&carriedVenue.Wayfinding.Count==1
        &&Math.Abs(carriedVenue.Timecode.Fps-30)<0.001&&carriedVenue.Integrations.Port==8799,
        "the venue — devices, fixtures, cues, moments, zones, boards, timecode and integrations — is saved in the .spg");
    var venueStore=new VenueStore(Path.Combine(Path.GetTempPath(),$"venue-replace-{Guid.NewGuid():N}.json"));
    venueStore.Replace(carriedVenue);
    Check(venueStore.State.Devices.Count==1&&venueStore.State.Devices[0].Port==6454
        &&Math.Abs(venueStore.State.Timecode.Fps-30)<0.001,"opening a game replaces the desk with the venue the file carries");
}
finally { if(File.Exists(venueShapePath))File.Delete(venueShapePath); }
// The ticker can rotate through only the games the operator chose, then their news, while score
// alerts remain a separate interruption.
var tickerEngine=new GameEngine();tickerEngine.NewGame("basketball");tickerEngine.SetTeams("Eagles","Tigers");
tickerEngine.SetLeagueGames([
    new LeagueGame{GameId="g1",Name="Early game",HomeTeam="Eagles",AwayTeam="Tigers",HomeScore=54,AwayScore=51,PeriodLabel="Q3",Clock="4:12",Status="live"},
    new LeagueGame{GameId="g2",Name="Other court",HomeTeam="Bears",AwayTeam="Wolves",HomeScore=40,AwayScore=38,PeriodLabel="Q2",Clock="1:03",Status="live"},
    new LeagueGame{GameId="g3",Name="Late game",HomeTeam="Hawks",AwayTeam="Falcons",HomeScore=70,AwayScore=70,PeriodLabel="Q4",Clock="0:20",Status="live"}
]);
tickerEngine.SetTickerSettings(["g1","g3"],["Playoff seeding is set","Doors open at six"],autoRotate:true,scoreAlerts:true,dwellSeconds:1,transitionSeconds:0.25);
var tickerItems=TickerRotation.Build(tickerEngine.State);
Check(TickerRotation.IsBound("Scores: {{LEAGUE_GAMES}}")&&!TickerRotation.IsBound("{{HOME_SCORE}}"),"the ticker recognizes both league ticker tokens and leaves ordinary text alone");
Check(TickerRotation.SelectedGames(tickerEngine.State).Select(game=>game.GameId).SequenceEqual(["g1","g3"]),"the ticker includes only the games chosen by the operator");
Check(tickerItems.Count==4&&tickerItems[0].Text.Contains("Eagles 54")&&tickerItems[1].Text.Contains("Hawks 70")&&tickerItems[2].Text.StartsWith("NEWS ·",StringComparison.Ordinal),"the ticker rotates the chosen games before the news headlines");
tickerEngine.Score(true,3);
var localAlert=TickerRotation.LocalScoreAlert(tickerEngine.State);
Check(localAlert.StartsWith("SCORE ALERT",StringComparison.Ordinal)&&localAlert.Contains("Eagles +3")&&localAlert.Contains("Tigers 0 – Eagles 3"),"a local score produces a ticker alert with the team, change and score");
tickerEngine.State.TickerScoreAlerts=false;
Check(TickerRotation.LocalScoreAlert(tickerEngine.State).Length==0,"switching score alerts off stops the ticker alert");
tickerEngine.SetTickerSettings([],["Only news"],autoRotate:true,scoreAlerts:true,dwellSeconds:1,transitionSeconds:0.25);
Check(TickerRotation.Build(tickerEngine.State).Count==1&&TickerRotation.Build(tickerEngine.State)[0].Text=="NEWS · Only news","clearing every chosen game leaves the news rotation usable on its own");
// Stage 0: the show spine publishes ordered events, one evaluator answers every rule, and an older
// game file arrives in the current shape instead of half-missing.
var spineEvents=new List<ShowEvent>();
using(var spineSubscription=ShowBus.Shared.Subscribe(spineEvents.Add))
{
    var first=ShowBus.Shared.Publish(ShowEventKind.Score,"Score","Home +2");
    var second=ShowBus.Shared.Publish(ShowEventKind.Media,"Media","Clip on air");
    Check(second.Sequence==first.Sequence+1,"the show spine stamps a growing sequence on every event");
    Check(spineEvents.Select(item=>item.Sequence).SequenceEqual([first.Sequence,second.Sequence]),
        "a subscriber sees events in publication order");
}
Check(ShowBus.Shared.Recent().Any(item=>item.Description=="Home +2"),"recent events are kept for the triggers page");
Check(ShowEventKinds.FromType("Score")==ShowEventKind.Score&&ShowEventKinds.FromType("Roster")==ShowEventKind.Roster
    &&ShowEventKinds.FromType("a type nobody knows")==ShowEventKind.System,"log types map onto the spine's event kinds");
var spineEngine=new GameEngine();spineEngine.NewGame("basketball");spineEngine.SetTeams("Eagles","Tigers");
var recorded=new List<ShowEvent>();
using(ShowBus.Shared.Subscribe(recorded.Add)){spineEngine.Score(true,2);spineEngine.RecordEvent("Media","Clip on air");}
Check(recorded.Count>=2&&recorded[0].Kind==ShowEventKind.Score&&recorded[^1].Kind==ShowEventKind.Media,
    "the engine publishes console scoring and media actions onto the same spine");
var spineRule=new AutomationRule{Enabled=true,Conditions=[new AutomationCondition{Field=AutomationField.HomeScore,Operator=AutomationOperator.GreaterOrEqual,Value=3}]};
spineEngine.Score(true,3);
Check(TriggerEvaluator.Matches(spineRule,spineEngine.State),"the shared evaluator answers the question the runtime asks");
spineRule.Enabled=false;
Check(!TriggerEvaluator.Matches(spineRule,spineEngine.State)&&TriggerEvaluator.Active([spineRule],spineEngine.State).Count==0,
    "a disabled rule is never live, whoever asks");
var spineWaitRule=new AutomationRule{Conditions=[
    new AutomationCondition{Field=AutomationField.HomeScore,Operator=AutomationOperator.GreaterOrEqual,Value=1},
    new AutomationCondition{Field=AutomationField.GameClock,Operator=AutomationOperator.Less,Value=60,WaitUntil=true}]};
var waitResult=TriggerEvaluator.Evaluate(spineWaitRule,spineEngine.State);
Check(waitResult.HasWait&&waitResult.Trigger&&!waitResult.WaitMet,
    "the evaluator reports the trigger and the wait condition separately");
var oldDocument=new GameFileDocument{Version=1,Game=new GameState(),Design=new ScorebugDocument{Displays=[new ScorebugDisplay{Layouts=[new ScorebugLayout{Id=""}],Automations=[new AutomationRule{Id="",Name=""}]}]}};
Check(ShowSchema.Migrate(oldDocument),"a version 1 game file is migrated when it is opened");
Check(oldDocument.Version==ShowSchema.CurrentGameFileVersion
    &&!string.IsNullOrWhiteSpace(oldDocument.Design!.Displays[0].Layouts[0].Id)
    &&!string.IsNullOrWhiteSpace(oldDocument.Design.Displays[0].Automations[0].Id)
    &&oldDocument.Design.Displays[0].Automations[0].Name.Length>0,
    "migration stamps the version and repairs missing layout and rule identities");
var oldGamePath=Path.Combine(Path.GetTempPath(),$"spine-v1-{Guid.NewGuid():N}.spg");
try
{
    File.WriteAllText(oldGamePath,JsonSerializer.Serialize(new GameFileDocument{Version=1,Game=new GameState{HomeTeam="Legacy"}}));
    var (legacyGame,_)=GameFiles.Read(oldGamePath);
    Check(legacyGame.HomeTeam=="Legacy","a version 1 .spg still opens exactly as it was written");
}
finally{if(File.Exists(oldGamePath))File.Delete(oldGamePath);}
// Stage 1: a run of show is built from the macro board, points at the macros rather than copying
// their steps, and a version 2 game gains one when it is opened.
var cueSource=new[]{new SavedMacro{Id="m2",Label="Second",Page=0,Row=1},new SavedMacro{Id="m1",Label="First",Page=0,Row=0}};
var builtCues=CueLists.FromMacros(cueSource);
Check(builtCues.Count==2&&builtCues[0].MacroId=="m1"&&builtCues[1].MacroId=="m2",
    "a first run of show follows the macro board's own order");
Check(CueLists.NextArmed(builtCues,0)==1&&CueLists.Previous(0,2)==1&&CueLists.Next(1,2)==0,
    "cue transport wraps at both ends and skips to the next armed cue");
builtCues[1].Armed=false;
Check(CueLists.NextArmed(builtCues,0)==0,"a disarmed cue is passed over by GO");
var cueState=new GameState{Cues=[new ShowCue{MacroId="m1",Name="Open"},new ShowCue{MacroId="m2"}],CueIndex=9};
CueLists.Normalize(cueState);
Check(cueState.CueIndex==1,"a stale cue marker is clamped to the end of the list on load");
var v2Document=new GameFileDocument{Version=2,Game=new GameState{Macros=[new SavedMacro{Id="m1",Label="Open",Row=0},new SavedMacro{Id="m2",Label="Close",Row=1}]}};
Check(ShowSchema.Migrate(v2Document),"a version 2 game file is migrated when the run of show arrives");
Check(v2Document.Version==ShowSchema.CurrentGameFileVersion&&v2Document.Game!.Cues.Count==2&&v2Document.Game.Cues[0].MacroId=="m1",
    "migration gives an older game one cue per macro without copying the steps");
var emptyCuesDocument=new GameFileDocument{Version=3,Game=new GameState{Macros=[new SavedMacro{Id="m1"}]}};
ShowSchema.Migrate(emptyCuesDocument);
Check(emptyCuesDocument.Game!.Cues.Count==0,"a current game with its cue list deliberately emptied is left alone");
// Workspaces and practice plans: tile spans clamp, page names survive, and a blank segment gets
// a readable name and a real length instead of saving as an empty countdown.
var spanMacro=new SavedMacro{Label="Wide",ColumnSpan=9,RowSpan=-2};
spanMacro.Normalize();
Check(spanMacro.ColumnSpan==2&&spanMacro.RowSpan==1,"a tile's span is clamped to the two-by-two board");
var spanCopy=spanMacro.Copy();
Check(spanCopy.ColumnSpan==2&&spanCopy.RowSpan==1,"a resized tile keeps its size when copied");
var practiceState=new GameState{PracticeSegments=[new PracticeSegment{Name="  ",Seconds=0}],PracticeIndex=5};
PracticePlans.Normalize(practiceState);
Check(practiceState.PracticeSegments[0].Name=="Drill"&&practiceState.PracticeSegments[0].Seconds==5&&practiceState.PracticeIndex==0,
    "a blank practice segment becomes a named five-second drill, and the marker is clamped");
// Stage 2: a team identity switch moves the whole identity between the two sides and can list
// exactly what changes before it is applied.
var switchState=new GameState{HomeTeam="Home",AwayTeam="Visitors",HomeAbbreviation="HOM",AwayAbbreviation="VIS",
    HomePrimaryColor="#FF111111",AwayPrimaryColor="#FF222222",HomeLogoPath="home.png",AwayLogoPath="away.png",HomeRecord="4-0",AwayRecord="0-4"};
var switchDiff=TeamIdentities.Diff(switchState);
Check(switchDiff.Any(row=>row.Field=="Name"&&row.Before=="Home"&&row.After=="Visitors"),
    "the team switch preview lists what its preflight diff will move");
TeamIdentities.Swap(switchState);
Check(switchState.HomeTeam=="Visitors"&&switchState.AwayTeam=="Home"&&switchState.HomeAbbreviation=="VIS"
    &&switchState.HomePrimaryColor=="#FF222222"&&switchState.HomeLogoPath=="away.png"&&switchState.HomeRecord=="0-4",
    "the team switch moves names, colors, logos and records together");
// Stage 2: element logic is stored with the element and evaluates its conditions against the game.
var logicState=new GameState{Down=3};
var logicRule=new ElementLogicRule
{
    Enter=ElementLogicAction.Pulse, Exit=ElementLogicAction.None,
    Conditions=[new AutomationCondition{Field=AutomationField.Down,Operator=AutomationOperator.GreaterOrEqual,Value=3}]
};
Check(logicRule.Matches(logicState),"an element logic rule matches the state it was written for");
logicState.Down=2;
Check(!logicRule.Matches(logicState),"an element logic rule stops matching when its condition clears");
var logicJson=JsonSerializer.Serialize(new ScorebugElement{Logic=[logicRule]});
var logicBack=JsonSerializer.Deserialize<ScorebugElement>(logicJson)!;
Check(logicBack.Logic.Count==1&&logicBack.Logic[0].Enter==ElementLogicAction.Pulse&&logicBack.Logic[0].Conditions[0].Field==AutomationField.Down,
    "element logic survives a save and reopen");
var blendElement=new ScorebugElement{Kind=ScorebugElementKind.Shape,BlendMode="Multiply"};
var blendBack=JsonSerializer.Deserialize<ScorebugElement>(JsonSerializer.Serialize(blendElement))!;
Check(blendBack.BlendMode=="Multiply","a layer's blend mode survives a save and reopen");
var catalogPath=Path.Combine(Path.GetTempPath(),$"sports-{Guid.NewGuid():N}.json");
try
{
    var catalog=new SportCatalog(catalogPath); catalog.Duplicate("basketball","Community Basketball");
    var custom=catalog.Custom.Single(); custom=catalog.AddOrUpdate(custom with { Periods=2, PeriodSeconds=600, Unit="Half", CountUp=true, ScoringOptions=[1,4] });
    var reloaded=new SportCatalog(catalogPath); Check(reloaded.Find(custom.Id)?.ScoringOptions.SequenceEqual([1,4])==true,"custom sport persists configurable scoring and game rules");
    var customGame=new GameEngine(reloaded); customGame.NewGame(custom.Id);
    Check(customGame.State.ClockSeconds==600&&customGame.State.ClockCountsUp&&customGame.State.TotalPeriods==2&&customGame.State.PeriodLabel=="Half","custom sport settings initialize a new game's rules");
    Check(!reloaded.Delete("basketball")&&reloaded.Delete(custom.Id),"built-in presets are protected while custom sports can be deleted");
}
finally { if(File.Exists(catalogPath))File.Delete(catalogPath); }
var templateEngine=new GameEngine();templateEngine.NewGame("football");templateEngine.SetFootballDistance(3);templateEngine.AddFootballYards(true,20);var downBug=ScoreboardTemplates.Bind("{{DOWNS}} / {{YARDS}}",templateEngine.State);Check(downBug.Contains("1st & 3")&&downBug.Contains("20–0"),"scorebug template binding exposes football down and yard stats");
var liveSource=new GameEngine();var liveOutput=new GameEngine();liveSource.NewGame("football");liveOutput.LoadFromState(liveSource.CloneState());liveSource.SetFootballDistance(2,31);liveSource.Score(true,6);liveOutput.UpdateLiveScoreClock(liveSource.State);Check(liveOutput.State.HomeScore==6&&liveOutput.State.YardsToGoal==35,"live output updates scores without publishing operator game-state edits");liveOutput.LoadFromState(liveSource.CloneState());liveSource.SetFootballDistance(1,20);liveOutput.UpdateLiveScoreClock(liveSource.State);Check(liveOutput.State.YardsToGoal==31,"live output retains explicit-publish sport-specific data");
var modeSource=new GameEngine();modeSource.NewGame("football");var modeOutput=new GameEngine();modeOutput.LoadFromState(modeSource.CloneState());modeSource.SetFootballDownMode(FootballDownMode.Goal);Check(GameEngine.StagedSignature(modeSource.State)!=GameEngine.StagedSignature(modeOutput.State),"the Yards/Goal/PAT choice waits for Update Output");modeOutput.UpdateLiveScoreClock(modeSource.State);Check(modeOutput.State.FootballDownMode==FootballDownMode.Normal,"a live output update does not take the staged down display mode");
var previewWas=GameEngine.DownPreviewEnabled;GameEngine.DownPreviewEnabled=true;try{var liveDown=new GameEngine();liveDown.NewGame("football");liveDown.SetFootballDistance(3,41);var liveDownTarget=new GameEngine();liveDownTarget.LoadFromState(liveDown.CloneState());liveDown.SetDown(2);liveDownTarget.UpdateLiveScoreClock(liveDown.State);Check(liveDownTarget.State.Down==2&&liveDownTarget.State.YardsToGo==3,"the down number publishes live while the distance and display mode wait");}finally{GameEngine.DownPreviewEnabled=previewWas;}
var iconPath=Path.Combine(Path.GetTempPath(),$"icons-{Guid.NewGuid():N}.json");try{var iconCatalog=new ScorebugCatalog(iconPath);iconCatalog.Update(layout=>{layout.Elements.Clear();layout.Elements.Add(new ScorebugElement{Name="Timeouts",Content="",Icon=ScorebugIcon.TimeoutBars,IconGap=7});layout.Elements.Add(new ScorebugElement{Name="Ball",Content="",Icon=ScorebugIcon.PossessionDot,IconFlipped=true});});var iconReloaded=new ScorebugCatalog(iconPath);Check(iconReloaded.Layout.Elements[0].Icon==ScorebugIcon.TimeoutBars&&Math.Abs(iconReloaded.Layout.Elements[0].IconGap-7)<0.001&&iconReloaded.Layout.Elements[1].Icon==ScorebugIcon.PossessionDot&&iconReloaded.Layout.Elements[1].IconFlipped,"timeout-bar gap and possession-dot icons persist in the scorebug layout");}finally{if(File.Exists(iconPath))File.Delete(iconPath);}
var layoutPath=Path.Combine(Path.GetTempPath(),$"scorebug-{Guid.NewGuid():N}.json");
try
{
    var catalog=new ScorebugCatalog(layoutPath);Check(catalog.Layout.Elements.Count>=8,"default scorebug has editable team, score, clock and logo elements");
    var logo=new ScorebugElement{Name="Sponsor bug",Kind=ScorebugElementKind.Logo,Content="SPONSOR",Animation=ScorebugAnimation.Pulse,X=1400,Y=-20,Opacity=1.5};
    catalog.Update(layout=>layout.Elements.Add(logo));
    var loaded=new ScorebugCatalog(layoutPath);var saved=loaded.Layout.Elements.Single(x=>x.Name=="Sponsor bug");
    Check(saved.Kind==ScorebugElementKind.Logo&&saved.Animation==ScorebugAnimation.Pulse&&saved.X==1280&&saved.Y==0&&saved.Opacity==1,"scorebug customization persists and clamps unsafe geometry");
    loaded.Update(layout=>layout.Elements.RemoveAll(x=>x.Id==logo.Id));Check(loaded.Layout.Elements.All(x=>x.Id!=logo.Id),"scorebug elements can be removed");
}
finally{if(File.Exists(layoutPath))File.Delete(layoutPath);}
engine.NewGame("football");engine.AdvanceDown();Check(engine.State.Down==2&&engine.State.YardsToGo==10,"football advances from first to second down");engine.AdvanceDown();engine.AdvanceDown();engine.AdvanceDown();Check(engine.State.Down==1,"football fourth down starts a new series");engine.SetFootballDistance(4,22);Check(engine.State.YardsToGo==4&&engine.State.YardsToGoal==22,"football yardage and distance are editable");
engine.SetDown(1);engine.SetFootballDistance(6);engine.SetFootballDownMode(FootballDownMode.Goal);Check(engine.State.DownDistanceDisplay=="1st & Goal","first and goal prints 1st & Goal");engine.SetFootballDownMode(FootballDownMode.Pat);Check(engine.State.DownDisplay=="PAT"&&engine.State.ToGoDisplay==""&&engine.State.DownDistanceDisplay=="PAT","the down line can become PAT after a touchdown");engine.SetFootballDownMode(FootballDownMode.TwoPoint);Check(engine.State.DownDistanceDisplay=="2 PT ATT","the down line can become 2 PT ATT after a touchdown");engine.SetFootballDownMode(FootballDownMode.None);Check(engine.State.DownDisplay==""&&engine.State.ToGoDisplay==""&&engine.State.DownDistanceDisplay==""&&ScoreboardTemplates.Bind("{{DOWNS}}",engine.State)=="","the down and distance can be blank");engine.SetFootballDownMode(FootballDownMode.Normal);Check(engine.State.DownDistanceDisplay=="1st & 6","normal down display comes back after a special mode");
engine.NewGame("football");engine.SetClockMessage(GameClockMessage.Final);Check(engine.State.GameClockText=="Final"&&ScoreboardTemplates.Bind("{{GAME_CLOCK}}",engine.State)=="Final"&&ScoreboardTemplates.Bind("{{GAME_CLOCK}}",engine.State,downCaps:true)=="FINAL","the game clock reads Final, and FINAL when the element's all-caps setting is on");engine.SetClockMessage(GameClockMessage.EndOfRegulation);Check(engine.State.GameClockText=="END OF REG."&&ScoreboardTemplates.Bind("{{GAME_CLOCK}}",engine.State)=="END OF REG.","the game clock can read End of Reg.");engine.SetClockMessage(GameClockMessage.Clock);Check(engine.State.GameClockText==GameEngine.FormatClock(engine.State.ClockSeconds),"the game clock returns to the running time");
var overtimeLabel=new GameEngine();overtimeLabel.NewGame("football");overtimeLabel.State.Period=overtimeLabel.State.TotalPeriods+1;overtimeLabel.SetClockMessage(GameClockMessage.Final);
Check(overtimeLabel.State.GameClockText=="Final"&&ScoreboardTemplates.Bind("{{GAME_CLOCK}}",overtimeLabel.State)=="Final","a final after overtime reads Final with the Always Final element style");
Check(ScoreboardTemplates.Bind("{{GAME_CLOCK}}",overtimeLabel.State,gameClockFinalStyle:GameClockFinalStyle.FinalOT)=="Final/OT"&&ScoreboardTemplates.Bind("{{GAME_CLOCK}}",overtimeLabel.State,downCaps:true,gameClockFinalStyle:GameClockFinalStyle.FinalOT)=="FINAL/OT","the Final/OT element style prints Final/OT after overtime");
Check(ScoreboardTemplates.Bind("{{GAME_CLOCK}}",overtimeLabel.State,gameClockFinalStyle:GameClockFinalStyle.FinalOTCount)=="Final/OT","the counted overtime style prints Final/OT after one overtime");
overtimeLabel.State.Period=overtimeLabel.State.TotalPeriods+2;overtimeLabel.State.ClockSeconds=0;
Check(ScoreboardTemplates.Bind("{{GAME_CLOCK}}",overtimeLabel.State,gameClockFinalStyle:GameClockFinalStyle.FinalOTCount)=="Final/2OT","the counted overtime style prints Final/2OT after two overtimes");
overtimeLabel.State.Period=overtimeLabel.State.TotalPeriods+1;overtimeLabel.State.ClockSeconds=0;
engine.NewGame("football");engine.SetPeriod(5);Check(PeriodDisplay.Format(engine.State)=="Overtime"&&ScoreboardTemplates.Bind("{{PERIOD}}",engine.State)=="OVERTIME"&&ScoreboardTemplates.Bind("{{PERIOD}}",engine.State,periodLowercase:true)=="Overtime","a fifth football period in the Full quarter style reads OVERTIME, or Overtime when lowercase is enabled");engine.SetPeriod(6);Check(PeriodDisplay.Format(engine.State)=="2Overtime"&&ScoreboardTemplates.Bind("{{PERIOD}}",engine.State)=="2OVERTIME","a sixth football period in the Full quarter style reads 2Overtime");
engine.SetPeriodFormat("Short");engine.SetPeriod(5);Check(PeriodDisplay.Format(engine.State)=="OT","the Short quarter style keeps the OT overtime label");
engine.SetPeriodFormat("BeforeQ");engine.SetPeriod(1);Check(PeriodDisplay.Format(engine.State)=="1Q"&&PeriodDisplay.Format(engine.State,"BeforeQ")=="1Q","the BeforeQ quarter format prints 1Q");engine.SetPeriod(2);Check(PeriodDisplay.Format(engine.State)=="2Q","the BeforeQ quarter format prints 2Q");engine.SetPeriod(6);Check(PeriodDisplay.Format(engine.State)=="2OT","the BeforeQ quarter format keeps overtime labels");
engine.NewGame("soccer");engine.AddCard(true);engine.AddCard(false,true);Check(engine.State.HomeYellowCards==1&&engine.State.AwayRedCards==1,"soccer yellow and red cards track per side");Check(engine.Undo()&&engine.State.AwayRedCards==0,"soccer card can be undone");
engine.NewGame("football");engine.SetFootballDownMode(FootballDownMode.Goal);
Check(engine.State.DownDistanceDisplay=="1st & Goal"&&engine.State.ToGoDisplay=="Goal",
    "the down line prints mixed case by default");
Check(ScoreboardTemplates.Bind("{{DOWNS}}",engine.State)=="1st & Goal"
    &&ScoreboardTemplates.Bind("{{DOWNS}}",engine.State,null,downCaps:true)=="1st & GOAL",
    "the full-caps down line is an element property, not a global preference");
engine.SetFootballDownMode(FootballDownMode.Inches);
Check(engine.State.ToGoDisplay=="Inches"&&engine.State.DownDistanceDisplay=="1st & Inches"
    &&ScoreboardTemplates.Bind("{{DOWNS}}",engine.State)=="1st & Inches"
    &&ScoreboardTemplates.Bind("{{DOWNS}}",engine.State,null,downCaps:true)=="1st & INCHES",
    "the inches down line reads 1st & Inches and caps only when the element asks");
engine.SetFootballDownMode(FootballDownMode.Normal);engine.State.Down=2;engine.State.DownPending=true;
Check(ScoreboardTemplates.Bind("{{DOWNS}}",engine.State,null,downCaps:true)=="2nd DOWN",
    "the full-caps element prints 2nd DOWN on the graphic");
engine.State.DownPending=false;
Check(engine.State.DownDistanceDisplay=="2nd & 10","the down line returns to mixed case when the element option is off");
engine.NewGame("football");engine.SetPlayClock(22);
Check(ScoreboardTemplates.Bind("{{PLAY_CLOCK}}",engine.State)=="22"
    &&ScoreboardTemplates.Bind("{{PLAY_CLOCK}}",engine.State,null,playClockColon:true)==":22",
    "the play-clock colon is an element property and prints :22");
engine.SetPlayClock(5);
Check(ScoreboardTemplates.Bind("{{PLAY_CLOCK}}",engine.State,null,playClockColon:true)==":5",
    "the colon alone adds no padding to a one-digit play clock");
Check(ScoreboardTemplates.Bind("{{PLAY_CLOCK}}",engine.State,playClockLeadingZero:true)=="05"
    &&ScoreboardTemplates.Bind("{{PLAY_CLOCK}}",engine.State,null,playClockColon:true,playClockLeadingZero:true)==":05"
    &&ScoreboardTemplates.Bind("{{PLAY_CLOCK}}",engine.State)=="5",
    "the play clock's leading zero is its own element property and works with the colon");
var sportsGame=Path.Combine(Path.GetTempPath(),$"sports-state-{Guid.NewGuid():N}.scoreboard");engine.NewGame("football");engine.SetFootballDistance(3,17);engine.AdvanceDown();engine.Save(sportsGame);var restored=new GameEngine();restored.Load(sportsGame);Check(restored.State.Down==2&&restored.State.YardsToGo==3&&restored.State.YardsToGoal==17,"sport-specific state persists in saved game");File.Delete(sportsGame);
engine.NewGame("baseball");engine.BaseballBall();engine.BaseballBall();engine.BaseballBall();engine.BaseballBall();Check(engine.State.Balls==0&&engine.State.Strikes==0,"four baseball balls reset the count");
engine.BaseballStrike();engine.BaseballStrike();engine.BaseballStrike(true);Check(engine.State.Strikes==2&&engine.State.Outs==0,"baseball foul at two strikes does not record a third strike");
engine.BaseballStrike();Check(engine.State.Strikes==0&&engine.State.Balls==0&&engine.State.Outs==1,"third strike records an out and resets the count");
engine.BaseballHit(true);Check(engine.State.HomeHits==1&&engine.State.Balls==0&&engine.State.Strikes==0,"baseball hit is credited and resets the count");Check(engine.Undo()&&engine.State.HomeHits==0,"baseball hit supports undo");
var baseballSave=Path.Combine(Path.GetTempPath(),$"baseball-{Guid.NewGuid():N}.scoreboard");engine.BaseballHit(false);engine.Save(baseballSave);var baseballReload=new GameEngine();baseballReload.Load(baseballSave);Check(baseballReload.State.AwayHits==1&&baseballReload.State.Outs==1,"baseball counts and hits persist in game saves");File.Delete(baseballSave);
engine.NewGame("basketball");engine.AddFoul(true);engine.SetShotClock(24);engine.ToggleShotClock();Thread.Sleep(1100);engine.Tick();Check(engine.State.HomeFouls==1&&engine.State.ShotClockSeconds<=23&&engine.State.ShotClockRunning,"basketball tracks fouls and runs an independent shot clock");engine.ResetShotClock();Check(engine.State.ShotClockSeconds==24&&!engine.State.ShotClockRunning,"basketball shot clock resets to 24 and stops");Check(engine.Undo()&&engine.State.ShotClockRunning,"basketball shot clock action can be undone");
engine.NewGame("football");engine.AddFootballYards(true,25);engine.AddTurnover(false);Check(engine.State.HomeYards==25&&engine.State.AwayTurnovers==1,"football tracks team yards and turnovers");Check(engine.Undo()&&engine.State.AwayTurnovers==0,"football turnover supports undo");
engine.NewGame("soccer");engine.AddSoccerShot(true);engine.AddSoccerCorner(false);Check(engine.State.HomeShots==1&&engine.State.AwayCorners==1,"soccer tracks shots and corners by team");
engine.NewGame("soccer");engine.SetTeams("<Home & Co>","Visitors");engine.AddSoccerShot(true);var report=GameReport.Build(engine.State);Check(report.Contains("&lt;Home &amp; Co&gt;")&&report.Contains("Event timeline")&&report.Contains("Shots: 1 — 0"),"game report escapes names and summarizes stats and timeline");
engine.NewGame("football");engine.SetTeams("<Home & Co>","Visitors");engine.SetFootballDistance(2,33);engine.AdvanceDown();engine.AddFootballYards(true,14);engine.AddTurnover(false);var footballReport=GameReport.Build(engine.State);Check(footballReport.Contains("2nd &amp; 2")&&footballReport.Contains("Total yards: &lt;Home &amp; Co&gt; 14")&&footballReport.Contains("Turnovers: 0 — 1"),"football report includes down, yardage, and turnovers");
engine.NewGame("basketball");engine.AddFoul(true);var basketballReport=GameReport.Build(engine.State);Check(basketballReport.Contains("Fouls: 1 — 0")&&basketballReport.Contains("Shot clock: 30s"),"basketball report includes fouls and shot clock");
engine.NewGame("baseball");engine.SetTeams("<Home & Co>","Visitors");engine.BaseballHit(true);var baseballReport=GameReport.Build(engine.State);Check(baseballReport.Contains("Hits: &lt;Home &amp; Co&gt; 1")&&baseballReport.Contains("Count: 0 balls"),"baseball report includes hits and count");
var detailedReportEngine=new GameEngine();detailedReportEngine.NewGame("soccer");detailedReportEngine.SetGameName("Friday Night");detailedReportEngine.SetTeamIdentity(true,"Home","HOM",null,"#FF112233","#FF445566",mascot:"Hawks",record:"10-2",ranking:"#3",divisionRecord:"5-1");detailedReportEngine.SetPenalty(true,"Holding",true);detailedReportEngine.AdjustStoppageClock(90);detailedReportEngine.EndGame();var detailedReport=GameReport.Build(detailedReportEngine.State);
Check(detailedReport.Contains("Friday Night")&&detailedReport.Contains("FINAL")&&detailedReport.Contains("Holding")&&detailedReport.Contains("Colors:")&&detailedReport.Contains("Stoppage / added time: 01:30"),"the HTML game report carries the fixture name, final status, penalty, team colors and stoppage time");
var calcReportGame=new GameEngine();calcReportGame.NewGame("football");calcReportGame.SetTeams("Home","Away");
calcReportGame.RecordGamePlay(new GamePlayRecord{Sequence=1,Period=1,ClockSeconds=600,Drive=1,HomeHasBall=true,Down=1,Distance=10,PlayType="Pass",YardsGained=25,AirYards=20,YardsAfterCatch=5,PasserName="Smith",ReceiverName="Jones",Description="Deep pass"});
calcReportGame.RecordGamePlay(new GamePlayRecord{Sequence=2,Period=1,ClockSeconds=540,Drive=1,HomeHasBall=true,Down=1,Distance=10,PlayType="Pass",YardsGained=15,IsScoring=true,ScoringHome=true,Points=7,ScoreType="Touchdown",PasserName="Smith",ReceiverName="Jones",Description="Long touchdown pass"});
calcReportGame.SaveDrive(new GameDriveRecord{Sequence=1,HomeHasBall=true,StartPeriod=1,StartClockSeconds=600,EndPeriod=1,EndClockSeconds=540,PossessionSeconds=45,Plays=2,Yards=40,PassingYards=40,Result="Touchdown",Notes="Report drive",ManualEdited=true});
var calcReportRoster=Roster.Create("Home report");var calcReportThrower=calcReportRoster.AddPlayer();calcReportThrower.Number=12;calcReportThrower.Name="Thrower";
foreach(var (statName,statValue) in new[]{("Completions",8),("Attempts",12),("Passing yards",120),("Passing TDs",2)})calcReportThrower.SetStat(statName,statValue);
var dataReport=GameReport.Build(calcReportGame.State,[calcReportRoster]);
Check(dataReport.Contains("Calculated team stats")&&dataReport.Contains("Drive stats")&&dataReport.Contains("Scoring timeline")&&dataReport.Contains("Play by play")&&dataReport.Contains("Player play summaries")&&dataReport.Contains("Calculated player stats"),"game report includes sections for calculated stats, drives, scoring timeline and play by play");
Check(dataReport.Contains("Report drive")&&dataReport.Contains("Long touchdown pass")&&dataReport.Contains("Deep pass")&&dataReport.Contains("1st &amp; 10")&&dataReport.Contains("Smith")&&dataReport.Contains("Thrower")&&dataReport.Contains("66.7%"),"game report prints drive details, scoring and play-by-play rows, player summaries and roster calculated stats");
Check(detailedReportEngine.State.Events.Any(item=>item.Type=="Game"&&item.Description.Contains("Friday Night"))&&detailedReportEngine.State.Events.Any(item=>item.Type=="Penalty"&&item.Description.Contains("Holding")),"new games, game names and penalties are all written to the event log");
engine.NewGame("football");engine.SetFootballDistance(4,18);engine.PreviousDown();Check(engine.State.Down==1&&engine.State.YardsToGo==4,"previous down steps back from first down safely");engine.AdvanceDown();engine.SetFootballDistance(7,42);engine.NewSeries();Check(engine.State.Down==1&&engine.State.YardsToGo==10,"new series resets the down to first and ten");Check(engine.Undo()&&engine.State.YardsToGo==7,"new series can be undone");
var seriesPulse=engine.State.AnimationPulse;engine.NewSeries();Check(engine.State.AnimationPulse==seriesPulse+1,"new series asks the graphic to replay its animation even when it is already 1st & 10");
engine.NewGame("football");engine.SetFootballDistance(3,41);engine.MarkPublished();engine.AdvanceDown();Check(engine.State.Down==2&&engine.State.YardsToGo==3&&engine.State.YardsToGoal==41,"next down keeps the distance and spot");Check(!engine.CanRecallLastDown,"recall waits for the new down to be published");engine.MarkPublished();engine.RecallLastDown();Check(engine.State.Down==1&&engine.State.YardsToGo==3&&engine.State.YardsToGoal==41,"recall puts back the down that was on air before");engine.SetFootballDistance(2,18);engine.MarkPublished();engine.RecallLastDown();Check(engine.State.YardsToGo==3&&engine.State.YardsToGoal==41,"recall restores the previously published spot");
var hardwareDowns=new GameEngine();hardwareDowns.NewGame("football");hardwareDowns.ApplyHardwareSnapshot(new DeviceSnapshot(Down:1,YardsToGo:10,BallOn:35));hardwareDowns.MarkPublished();hardwareDowns.ApplyHardwareSnapshot(new DeviceSnapshot(Down:2,YardsToGo:7,BallOn:40));Check(hardwareDowns.State.Down==2&&hardwareDowns.State.YardsToGo==7,"a console frame moves the down");Check(!hardwareDowns.CanRecallLastDown,"recall waits for the console's new down to be published");hardwareDowns.MarkPublished();hardwareDowns.RecallLastDown();Check(hardwareDowns.State.Down==1&&hardwareDowns.State.YardsToGo==10&&hardwareDowns.State.YardsToGoal==35,"a recall restores the down that was on air before");hardwareDowns.ApplyHardwareSnapshot(new DeviceSnapshot(Down:2,YardsToGo:7,BallOn:40));hardwareDowns.ApplyHardwareSnapshot(new DeviceSnapshot(Down:2,YardsToGo:7,BallOn:40));hardwareDowns.MarkPublished();hardwareDowns.RecallLastDown();Check(hardwareDowns.State.Down==1&&hardwareDowns.State.YardsToGo==10,"a repeated controller frame still recalls the down before it");
var liveHardwareLastDown=new GameEngine();liveHardwareLastDown.NewGame("football");liveHardwareLastDown.HardwareControlled=true;liveHardwareLastDown.ApplyHardwareSnapshot(new DeviceSnapshot(Down:1,YardsToGo:10,BallOn:35,HomePossession:true));liveHardwareLastDown.MarkPublished();liveHardwareLastDown.ApplyHardwareSnapshot(new DeviceSnapshot(Down:2,YardsToGo:7,BallOn:40,HomePossession:false));liveHardwareLastDown.MarkPublished();Check(liveHardwareLastDown.CanRecallLastDown,"live hardware down change arms Last Down");liveHardwareLastDown.RecallLastDown();Check(liveHardwareLastDown.State.Down==1&&liveHardwareLastDown.State.YardsToGo==10&&liveHardwareLastDown.State.YardsToGoal==35&&liveHardwareLastDown.State.HomePossession,"Last Down restores down, distance, ball spot and possession like the Daktronics recall key");liveHardwareLastDown.ApplyHardwareSnapshot(new DeviceSnapshot(Down:2,YardsToGo:7,BallOn:40,HomePossession:false,ClockSeconds:200));Check(liveHardwareLastDown.State.Down==1&&liveHardwareLastDown.State.YardsToGo==10&&liveHardwareLastDown.State.ClockSeconds==200,"a repeated controller frame does not undo Last Down, while its clock still updates");liveHardwareLastDown.ApplyHardwareSnapshot(new DeviceSnapshot(Down:3,YardsToGo:5,BallOn:45,HomePossession:false));Check(liveHardwareLastDown.State.Down==3&&liveHardwareLastDown.State.YardsToGo==5&&!liveHardwareLastDown.State.HomePossession,"a new controller down clears the Last Down hold");
engine.NewGame("football");Check(PeriodDisplay.Format(engine.State)=="Quarter 1","default period label is Quarter 1");engine.SetPeriodFormat("Short");Check(PeriodDisplay.Format(engine.State)=="Q1"&&ScoreboardTemplates.Bind("{{PERIOD}}",engine.State)=="Q1","short period label is Q1");Check(ScoreboardTemplates.Bind("{{PERIOD}}",engine.State,"Full")=="QUARTER 1"&&ScoreboardTemplates.Bind("{{PERIOD}}",engine.State,"Number")=="1","a studio element can choose its own quarter style");engine.SetPeriodFormat("Number");Check(PeriodDisplay.Format(engine.State)=="1","numeric period label is a bare number");engine.SetPeriodFormat("Ordinal");Check(PeriodDisplay.Format(engine.State)=="1st","ordinal period label is 1st");Check(ScoreboardTemplates.Bind("{{PERIOD}}",engine.State,"Ordinal")=="1ST"&&ScoreboardTemplates.Bind("{{PERIOD}}",engine.State,"Ordinal",periodLowercase:true)=="1st","an element can print the quarter's letters in lower case");var periodReport=GameReport.Build(engine.State);Check(periodReport.Contains("1 of 4"),"game report honors the selected period format");engine.NewGame("soccer");engine.SetPeriodFormat("Short");Check(PeriodDisplay.Format(engine.State)=="Half 1","period format only applies to quarter-based sports");
var ordinalPath=Path.Combine(Path.GetTempPath(),$"ordinal-{Guid.NewGuid():N}.json");try{var ordinalCatalog=new ScorebugCatalog(ordinalPath);ordinalCatalog.Update(layout=>layout.Elements.Add(new ScorebugElement{Name="Ordinal",Content="{{PERIOD}}",PeriodFormat="Ordinal"}));Check(new ScorebugCatalog(ordinalPath).Layout.Elements[^1].PeriodFormat=="Ordinal","an element's ordinal quarter style survives a save");}finally{if(File.Exists(ordinalPath))File.Delete(ordinalPath);}
var shapeLayout=new ScorebugElement{Kind=ScorebugElementKind.Shape,Shape=ScorebugShape.Parallelogram};var shapeCatalogPath=Path.Combine(Path.GetTempPath(),$"shape-{Guid.NewGuid():N}.json");try{var catalog=new ScorebugCatalog(shapeCatalogPath);catalog.Update(layout=>layout.Elements.Add(shapeLayout));var reloaded=new ScorebugCatalog(shapeCatalogPath);Check(reloaded.Layout.Elements[^1].Shape==ScorebugShape.Parallelogram,"scorebug shapes persist in the studio layout, including the parallelogram");var roundedLayout=new ScorebugElement{Kind=ScorebugElementKind.Shape,Shape=ScorebugShape.Rectangle,CornerRadius=24};catalog.Update(layout=>layout.Elements.Add(roundedLayout));var roundedReloaded=new ScorebugCatalog(shapeCatalogPath);Check(Math.Abs(roundedReloaded.Layout.Elements[^1].CornerRadius-24)<0.001,"a rectangle keeps its corner radius across a save");}finally{if(File.Exists(shapeCatalogPath))File.Delete(shapeCatalogPath);}
Check(ClockFormat.TryParse("10:30",out var parsedClock)&&parsedClock==630,"MM:SS clock entry parses minutes and seconds");Check(ClockFormat.TryParse("1:05",out var shortClock)&&shortClock==65,"single-digit minutes parse correctly");Check(ClockFormat.TryParse("720",out var rawClock)&&rawClock==720,"plain seconds still parse");Check(!ClockFormat.TryParse("10:75",out _)&&!ClockFormat.TryParse("abc",out _),"invalid clock entry is rejected");Check(ClockFormat.Format(630)=="10:30"&&ClockFormat.Format(0)=="00:00","clock formatting round trips");
var clockElementState=new GameState{ClockSeconds=599};
Check(ScoreboardTemplates.Bind("{{GAME_CLOCK}}",clockElementState,gameClockLeadingZero:false)=="9:59"
    &&ScoreboardTemplates.Bind("{{GAME_CLOCK}}",clockElementState)=="09:59",
    "a game clock's leading zero is an element property");
Check(LeagueCloudImport.TryParseClock("90:00",out var soccerCloudClock)&&soccerCloudClock==5400,"a cloud game clock can run past 59 minutes, including soccer's 90:00");
var selectiveEngine=new GameEngine();selectiveEngine.NewGame("basketball");selectiveEngine.SetScore(true,7);selectiveEngine.SetScore(false,3);selectiveEngine.SetClock(321);selectiveEngine.SetPeriod(3);
var scoreImport=LeagueCloudImport.Apply(selectiveEngine,new LeagueGame{HomeScore=42,AwayScore=99,Clock="99:99",Period=1},[LeagueImportField.HomeScore]);
Check(scoreImport.Count==1&&selectiveEngine.State.HomeScore==42&&selectiveEngine.State.AwayScore==3&&selectiveEngine.State.ClockSeconds==321&&selectiveEngine.State.Period==3,"importing one cloud field leaves every other scoreboard value alone");
var clockImport=LeagueCloudImport.Apply(selectiveEngine,new LeagueGame{HomeScore=99,AwayScore=99,Clock="12:34",Period=1},[LeagueImportField.GameClock]);
Check(clockImport.Count==1&&selectiveEngine.State.ClockSeconds==754&&selectiveEngine.State.HomeScore==42&&selectiveEngine.State.AwayScore==3&&selectiveEngine.State.Period==3,"a clock from another cloud game can be imported without clobbering scores");
var tickerPath=Path.Combine(Path.GetTempPath(),$"ticker-{Guid.NewGuid():N}.json");try{var tickerCatalog=new ScorebugCatalog(tickerPath);tickerCatalog.Update(layout=>layout.Elements.Add(new ScorebugElement{Name="Ribbon",Kind=ScorebugElementKind.Text,Content="ONE | TWO",Ticker=true,TickerSpeed=140,TickerReverse=true}));var tickerReloaded=new ScorebugCatalog(tickerPath);var tickerElement=tickerReloaded.Layout.Elements.Single(element=>element.Name=="Ribbon");Check(tickerElement.Ticker&&Math.Abs(tickerElement.TickerSpeed-140)<0.001&&tickerElement.TickerReverse,"a bottom-screen ticker, its speed and direction persist with the layout");}finally{if(File.Exists(tickerPath))File.Delete(tickerPath);}
engine.NewGame("football");Check(engine.State.HomeTimeouts==3&&engine.State.AwayTimeouts==3,"new games take the timeout count from the sport profile");var timeoutCatalogPath=Path.Combine(Path.GetTempPath(),$"timeouts-{Guid.NewGuid():N}.json");try{var timeouts=new SportCatalog(timeoutCatalogPath);timeouts.SaveProfile(timeouts.Find("football")! with { Timeouts=7 });var reloaded=new SportCatalog(timeoutCatalogPath);Check(reloaded.Find("football")!.Timeouts==3,"editing a football profile clamps its timeout override to three");var overrideGame=new GameEngine(reloaded);overrideGame.NewGame("football");Check(overrideGame.State.HomeTimeouts==3&&overrideGame.State.HomeTimeoutLimit==3,"football timeouts never exceed three in a new game");Check(reloaded.ResetOverride("football")&&reloaded.Find("football")!.Timeouts==3,"resetting an override restores the preset");}finally{if(File.Exists(timeoutCatalogPath))File.Delete(timeoutCatalogPath);}
engine.NewGame("soccer");var stat=engine.AddStat("Turnovers");engine.AdjustStat(stat.Id,2);engine.AdjustStat(stat.Id,1);Check(engine.State.Stats.First(s=>s.Id==stat.Id).Value==3,"custom values track a single value");Check(ScoreboardTemplates.Bind("{{STAT:Turnovers}}",engine.State)=="3"&&ScoreboardTemplates.Bind("{{stat:turnovers}}",engine.State)=="3","custom value tokens display the value");Check(ScoreboardTemplates.Bind("{{STAT:Missing}}",engine.State)=="","missing custom value tokens render empty");Check(engine.Undo()&&engine.State.Stats.First(s=>s.Id==stat.Id).Value==2,"custom value changes are undoable");var statsReport=GameReport.Build(engine.State);Check(statsReport.Contains("Custom values")&&statsReport.Contains("Turnovers: 2"),"game report lists custom values");engine.RemoveStat(stat.Id);Check(engine.State.Stats.All(s=>s.Id!=stat.Id)&&engine.State.Stats.Count>0,"custom values can be removed without clearing the starters");
var snapClock=engine.AddStat("Last ball snapped",clock:true,startSeconds:45,pinned:true);Check(snapClock.Display=="00:45"&&snapClock.Pinned&&snapClock.IsClock,"a custom value can start as a pinned clock with its own starting time");engine.ToggleStatClock(snapClock.Id);Thread.Sleep(1100);engine.Tick();var tickingSnap=engine.State.Stats.First(s=>s.Id==snapClock.Id);Check(tickingSnap.ClockSeconds==44&&tickingSnap.ClockRunning,"a running custom clock counts down when the game ticks");var clockTarget=new GameEngine();clockTarget.LoadFromState(engine.CloneState());engine.SetStatText(snapClock.Id,"00:30");clockTarget.UpdateLiveScoreClock(engine.State);Check(clockTarget.State.Stats.First(s=>s.Id==snapClock.Id).ClockSeconds==30,"a custom clock value publishes live like the game clock");engine.ResetStatClock(snapClock.Id);Check(engine.State.Stats.First(s=>s.Id==snapClock.Id).ClockSeconds==45&&!engine.State.Stats.First(s=>s.Id==snapClock.Id).ClockRunning,"resetting a custom clock returns it to its starting time and stops it");engine.SetStatPinned(snapClock.Id,false);Check(!engine.State.Stats.First(s=>s.Id==snapClock.Id).Pinned,"a custom value can be unpinned from the first page");
// A custom clock can count down to a real-world time, not only a fixed length.
Check(ClockFormat.TryParseTimeOfDay("4:30 pm",out var fourThirty)&&fourThirty==16*3600+30*60
    &&ClockFormat.TryParseTimeOfDay("4:22:05 pm",out var fourTwentyTwo)&&fourTwentyTwo==16*3600+22*60+5
    &&ClockFormat.TryParseTimeOfDay("16:30",out var sixteenThirty)&&sixteenThirty==fourThirty
    &&ClockFormat.FormatTimeOfDay(fourThirty)=="4:30 PM","a real-world target time parses 4:30 pm, 4:22:05 pm and 24-hour input");
var targetEngine=new GameEngine();targetEngine.NewGame("football");
var targetClock=targetEngine.AddStat("Kickoff countdown",clock:true,targetSeconds:fourThirty);
Check(targetClock.HasClockTarget&&targetClock.ClockTargetSeconds==fourThirty&&targetClock.ClockTargetAt is not null&&targetClock.ClockSeconds>0,"a custom clock can count down to a real-world time");
var targetIndex=targetEngine.State.Stats.FindIndex(s=>s.Id==targetClock.Id);
targetEngine.State.Stats[targetIndex]=targetEngine.State.Stats[targetIndex] with { ClockTargetAt=DateTime.Now.AddSeconds(1),ClockSeconds=1,ClockRunning=true };
Thread.Sleep(1200);targetEngine.Tick();
var expiredTarget=targetEngine.State.Stats.First(s=>s.Id==targetClock.Id);
Check(expiredTarget.ClockSeconds==0&&!expiredTarget.ClockRunning&&expiredTarget.ClockTargetAt is null,"a real-world target clock stops at 0:00 when the time arrives");
targetEngine.ResetStatClock(targetClock.Id);
var resetTarget=targetEngine.State.Stats.First(s=>s.Id==targetClock.Id);
Check(resetTarget.HasClockTarget&&!resetTarget.ClockRunning&&resetTarget.ClockTargetAt>DateTime.Now,"resetting a target clock re-arms the next occurrence and stops it");
targetEngine.ToggleStatClock(targetClock.Id);
Check(targetEngine.State.Stats.First(s=>s.Id==targetClock.Id).ClockRunning,"a target clock can be started again");
targetEngine.SetStatClock(targetClock.Id,30);
Check(!targetEngine.State.Stats.First(s=>s.Id==targetClock.Id).HasClockTarget,"typing an exact time turns a target clock back into an ordinary clock");
engine.NewGame("football");Check(CommonStats.DefaultsFor("football").Contains("Field goal attempts")&&CommonStats.DefaultsFor("football").Contains("Turnovers")&&engine.State.Stats.Select(s=>s.Name).SequenceEqual(CommonStats.DefaultsFor("football")),"new football games start with useful custom values");var exact=engine.AddStat("Penalties");engine.SetStat(exact.Id,4);Check(engine.State.Stats.First(s=>s.Name=="Penalties").Value==4,"typed custom values set the exact count");engine.SetStat(exact.Id,1);Check(engine.Undo()&&engine.State.Stats.First(s=>s.Name=="Penalties").Value==4,"typed custom values are undoable");var scoreSequenceBefore=engine.State.LastScoreSequence;engine.Score(true,6);Check(engine.State.LastScoreSequence==scoreSequenceBefore+1&&engine.State.LastScoreAmount==6,"a scoring action carries a sequence the graphic can react to");engine.SetClock(42);Check(engine.State.LastScoreSequence==scoreSequenceBefore+1,"clock updates do not fire another score event");engine.SetScore(true,7);Check(engine.State.LastScoreSequence==scoreSequenceBefore+2&&engine.State.LastScoreAmount==1&&engine.State.LastScoreHome,"typing a new total is a score change, so its celebration can play");
engine.SetScore(true,7);Check(engine.State.LastScoreSequence==scoreSequenceBefore+2,"typing the score it already is does not fire another celebration");var stagedBefore=GameEngine.StagedSignature(engine.State);engine.Score(true,6);engine.SetClock(42);engine.SetPlayClock(12);Check(GameEngine.StagedSignature(engine.State)==stagedBefore,"score and clocks are published live instead of staged");engine.SetTeams("Home","Away");Check(GameEngine.StagedSignature(engine.State)==stagedBefore,"team name changes publish live like scores");engine.AdvanceDown();Check(GameEngine.StagedSignature(engine.State)!=stagedBefore,"down and distance wait for an explicit output update");
var liveNames=new GameEngine();liveNames.NewGame("football");var nameTarget=new GameEngine();nameTarget.LoadFromState(liveNames.CloneState());liveNames.SetTeams("Home Team","Away Team");nameTarget.UpdateLiveScoreClock(liveNames.State);Check(nameTarget.State.HomeTeam=="Home Team"&&nameTarget.State.HomeAbbreviation=="HT","live publishing carries renamed teams to the output");
var typedNames=new GameEngine();typedNames.NewGame("football");var typedTarget=new GameEngine();typedTarget.LoadFromState(typedNames.CloneState());typedNames.SetTeams("New England","ny giants");Check(ScoreboardTemplates.Bind("{{HOME_TEAM}} vs {{AWAY_TEAM}}",typedNames.State)=="New England vs ny giants","scorebug renders the full team name in the case the operator typed");Check(ScoreboardTemplates.Bind("{{HOME_ABBR}}/{{AWAY_ABBR}}",typedNames.State)=="NE/NG","abbreviation tokens still render initials for compact labels");typedTarget.UpdateLiveScoreClock(typedNames.State);Check(ScoreboardTemplates.Bind("{{HOME_TEAM}} vs {{AWAY_TEAM}}",typedTarget.State)=="New England vs ny giants","live publishing carries the typed team name to the on-air graphic");
engine.NewGame("football");engine.SetFootballDistance(3,74);Check(engine.State.YardsToGoal==50,"the ball spot stops at the 50-yard line");engine.SetPossession(false);Check(engine.State.YardsToGoal==50&&ScoreboardTemplates.Bind("{{BALL_ON}}",engine.State)=="50","the ball spot is not tied to possession");engine.SetFootballDistance(3,-6);Check(engine.State.YardsToGoal==0,"the ball spot stops at the goal line");
engine.NewGame("football");engine.SetTeams("Home Team","Away Team");engine.SetFootballDistance(2,37);Check(engine.State.BallOnHomeSide&&ScoreboardTemplates.Bind("{{BALL_SIDE}}",engine.State)=="HT","the ball spot starts on the home half of the field");engine.SetPossession(false);Check(ScoreboardTemplates.Bind("{{BALL_SIDE}}",engine.State)=="HT"&&engine.State.YardsToGoal==37,"possession does not decide which half the ball is on");var beforeSide=GameEngine.StagedSignature(engine.State);engine.SetBallSide(false);Check(ScoreboardTemplates.Bind("{{BALL_SIDE}}",engine.State)=="AT"&&ScoreboardTemplates.Bind("{{BALL_SIDE_SPOT}}",engine.State)=="AT 37","the ball spot can sit on the visitors' half");Check(GameEngine.StagedSignature(engine.State)!=beforeSide,"a ball-side change waits for Update Output");Check(engine.Undo()&&engine.State.BallOnHomeSide,"moving the ball to the other half can be undone");
var sameCatalogPath=Path.Combine(Path.GetTempPath(),$"same-{Guid.NewGuid():N}.json");try{var liveCatalog=new SportCatalog(sameCatalogPath);var liveEngine=new GameEngine(liveCatalog);liveEngine.NewGame("football");liveCatalog.SaveProfile(liveCatalog.Find("football")! with { Timeouts=2, ScoringOptions=[1,2,3,6] });liveEngine.NewGame("football");Check(liveEngine.State.HomeTimeouts==2&&liveEngine.State.ScoringOptions.Contains(6),"a sport profile edited while the app runs reaches the next new game without a relaunch");}finally{if(File.Exists(sameCatalogPath))File.Delete(sameCatalogPath);}
var autosaveFolder=Path.Combine(Path.GetTempPath(),$"autosaves-{Guid.NewGuid():N}");AutosaveStore.UseFolder(autosaveFolder);try{var auto=new GameEngine();auto.NewGame("football");auto.SetTeams("Home Squad","Away Squad");auto.Score(true,7);AutosaveStore.Save(auto);AutosaveStore.Save(auto);var points=AutosaveStore.List();Check(points.Count==1&&points[0].HomeScore==7&&points[0].HomeTeam=="Home Squad","autosaves keep one recoverable point inside the same minute");Check(points[0].Path.EndsWith(".spg",StringComparison.OrdinalIgnoreCase),"autosaves are stored as .spg game files");auto.SetGameName("Friday Night");AutosaveStore.Save(auto);var named=AutosaveStore.List();Check(named[0].Title=="Friday Night"&&named[0].Detail.StartsWith("Away Squad 0 – 7 Home Squad",StringComparison.Ordinal),"an autosave shows its game name with the score details below it");var unnamedAutosave=new AutosaveEntry("x",DateTimeOffset.Now,"football","Away","Home",0,0);Check(unnamedAutosave.Title=="Untitled","an unnamed autosave is labelled Untitled");
auto.NewGame("football");var afterNewGame=AutosaveStore.Save(auto,startNewPoint:true);Check(afterNewGame.Count==2&&afterNewGame[0].HomeScore==0&&afterNewGame[1].HomeScore==7,"a new game starts its own recoverable point and leaves the previous game recoverable");for(var i=0;i<AutosaveStore.Keep+3;i++)AutosaveStore.Save(auto,startNewPoint:true);Check(AutosaveStore.List().Count==AutosaveStore.Keep,$"autosaves are pruned to the newest {AutosaveStore.Keep} points");
// Delete all clears the folder, including a file that is too damaged to read as a game.
File.WriteAllText(Path.Combine(autosaveFolder,"autosave-broken.spg"),"not a game");
var deleted=AutosaveStore.DeleteAll();
Check(deleted>=AutosaveStore.Keep+1&&AutosaveStore.List().Count==0&&Directory.GetFiles(autosaveFolder).All(path=>!path.EndsWith(".spg",StringComparison.OrdinalIgnoreCase)),$"deleting all autosaves empties the folder ({deleted} removed)");
// ---------- every show file carries the new design fields ----------
var showPath=Path.Combine(Path.GetTempPath(),$"show-{Guid.NewGuid():N}.spg");
var showDesignPath=Path.Combine(Path.GetTempPath(),$"show-design-{Guid.NewGuid():N}.json");
var showSplPath=Path.Combine(Path.GetTempPath(),$"show-{Guid.NewGuid():N}.spl");
var showSpdPath=Path.Combine(Path.GetTempPath(),$"show-{Guid.NewGuid():N}.spd");
var showAutoFolder=Path.Combine(Path.GetTempPath(),$"show-autosaves-{Guid.NewGuid():N}");
try
{
    var showCatalog=new ScorebugCatalog(showDesignPath);
    var showLayoutId=showCatalog.Layout.Id;
    var pop=MotionClip.ScoreAnimationPreset("Pop");
    showCatalog.Update(layout=>{
        layout.ScoreAnimations.Add(new ScoreAnimationRule{Amount=3,Clip=pop,Seconds=1.25});
        layout.TransitionVideoPath="C:\\show\\default.mp4";
        layout.TransitionVideoStartSeconds=2;
        layout.TransitionVideoCutSeconds=0.4;
    });
    var pairVideo=new VideoTransition{Name="Pair video",Path="C:\\show\\pair.mp4",MarkInSeconds=1.5,CutSeconds=0.5,ChromaKeyColor="#FF00B140",ChromaKeyTolerance=0.2};
    showCatalog.SaveVideoTransition(pairVideo);
    showCatalog.SaveLayoutTransition(new LayoutTransitionRule{FromLayoutId=showLayoutId,ToLayoutId=showLayoutId,Transition=LayoutTransition.SlideLeft,Seconds=0.7,VideoPath=pairVideo.Path,VideoStartSeconds=1.5,VideoCutSeconds=0.5,VideoChromaKeyColor="#FF00B140",VideoChromaKeyTolerance=0.2});
    showCatalog.ActiveDisplay.Broadcast.Standard="2160p60";
    var showVenue=new VenueState();showVenue.Devices.Add(new VenueDevice{Name="Console",Protocol=ControlProtocol.ArtNet,Address="10.0.0.9",Port=6454});
    var showEngine=new GameEngine();showEngine.NewGame("football");showEngine.SetTeams("Home","Away");showEngine.Score(true,6);
    var showTarget=showEngine.AddStat("Kickoff",clock:true,targetSeconds:fourThirty);
    showEngine.Save(showPath,showCatalog.ExportDocument(),showVenue);
    var (showSavedGame,showSavedDesign)=GameFiles.Read(showPath);
    var showSavedVenue=GameFiles.ReadVenue(showPath);
    Check(showSavedGame.HomeScore==6&&showSavedGame.Stats.Any(stat=>stat.Id==showTarget.Id&&stat.ClockTargetSeconds==fourThirty),
        ".spg saves the whole game, including a real-world target timer");
    Check(showSavedDesign is not null
        &&showSavedDesign.Displays.SelectMany(display=>display.Layouts).Any(layout=>layout.ScoreAnimations.Any(rule=>rule.Amount==3&&rule.Seconds==1.25))
        &&showSavedDesign.Displays.SelectMany(display=>display.Layouts).Any(layout=>layout.TransitionVideoPath=="C:\\show\\default.mp4")
        &&showSavedDesign.VideoTransitions.Any(video=>video.Path==pairVideo.Path)
        &&showSavedDesign.LayoutTransitions.Any(rule=>rule.VideoPath==pairVideo.Path&&Math.Abs(rule.VideoStartSeconds-1.5)<0.001),
        ".spg saves the design: score timing, default video, video library and pair video");
    Check(showSavedVenue?.Devices.Any(device=>device.Port==6454)==true,".spg saves the venue with the game and design");
    var freshCatalog=new ScorebugCatalog(Path.Combine(Path.GetTempPath(),$"fresh-{Guid.NewGuid():N}.json"));
    freshCatalog.ApplyDocument(showSavedDesign);
    Check(freshCatalog.Layout.ScoreAnimations.Any(rule=>rule.Amount==3&&rule.Seconds==1.25)
        &&freshCatalog.Layout.TransitionVideoPath=="C:\\show\\default.mp4"
        &&freshCatalog.LayoutTransitions.Any(rule=>rule.VideoPath==pairVideo.Path),
        "opening the .spg design restores score timing, the default video and the pair video");
    ScorebugFiles.SaveLayout(showSplPath,showCatalog.Layout);
    var savedLayout=ScorebugFiles.LoadLayout(showSplPath);
    Check(savedLayout is not null&&savedLayout.ScoreAnimations.Any(rule=>rule.Amount==3&&rule.Seconds==1.25)
        &&savedLayout.TransitionVideoPath=="C:\\show\\default.mp4"&&savedLayout.TransitionVideoStartSeconds==2,
        ".spl saves one layout with score timing and its video hand-over");
    ScorebugFiles.SaveDisplay(showSpdPath,showCatalog.ActiveDisplay);
    var savedDisplay=ScorebugFiles.LoadDisplay(showSpdPath);
    Check(savedDisplay is not null&&savedDisplay.Broadcast.Standard=="2160p60"
        &&savedDisplay.Layouts.Any(layout=>layout.ScoreAnimations.Any(rule=>rule.Amount==3&&rule.Seconds==1.25)),
        ".spd saves a display with its 4K broadcast raster and every layout");
    AutosaveStore.UseFolder(showAutoFolder);
    AutosaveStore.Save(showEngine,true,showCatalog.ExportDocument());
    var autoPoint=AutosaveStore.List().FirstOrDefault();
    var (autoGame,autoDesign)=autoPoint is null?(new GameState(),null):GameFiles.Read(autoPoint.Path);
    Check(autoPoint is not null&&autoGame.HomeScore==6&&autoDesign is not null
        &&autoDesign.Displays.SelectMany(display=>display.Layouts).Any(layout=>layout.ScoreAnimations.Any(rule=>rule.Amount==3&&rule.Seconds==1.25)),
        "an autosave .spg keeps the game and the design, including score timing");
}
finally
{
    AutosaveStore.UseFolder(null);
    foreach(var path in new[]{showPath,showDesignPath,showSplPath,showSpdPath}){try{if(File.Exists(path))File.Delete(path);}catch{}}
    try{if(Directory.Exists(showAutoFolder))Directory.Delete(showAutoFolder,true);}catch{}
}
// A pair video belongs to the take, not to the layout: the next plain take must use the design.
var pairCatalogPath=Path.Combine(Path.GetTempPath(),$"pair-{Guid.NewGuid():N}.json");
var pairVideoPath=Path.Combine(Path.GetTempPath(),$"pair-{Guid.NewGuid():N}.mp4");
try
{
    File.WriteAllBytes(pairVideoPath,[0,1,2,3]);
    var pairCatalog=new ScorebugCatalog(pairCatalogPath);
    var pairLayoutId=pairCatalog.Layout.Id;
    pairCatalog.Update(layout=>layout.TransitionVideoPath="C:\\show\\default.mp4");
    pairCatalog.SaveLayoutTransition(new LayoutTransitionRule{FromLayoutId=pairLayoutId,ToLayoutId=pairLayoutId,Transition=LayoutTransition.Fade,Seconds=0.5,VideoPath=pairVideoPath});
    pairCatalog.PublishLayout(pairCatalog.ActiveDisplay.Id,0);
    Check(pairCatalog.Layout.TransitionVideoPath=="C:\\show\\default.mp4"
        &&pairCatalog.Layout.PublishedMotion?.VideoPath==pairVideoPath,
        "a pair video is recorded on the take and does not overwrite the layout's default video");
    pairCatalog.RemoveLayoutTransition(pairLayoutId,pairLayoutId);
    pairCatalog.PublishLayout(pairCatalog.ActiveDisplay.Id,0);
    Check(pairCatalog.Layout.TransitionVideoPath=="C:\\show\\default.mp4"
        &&pairCatalog.Layout.PublishedMotion?.VideoPath=="C:\\show\\default.mp4",
        "the next plain take uses the layout's own video again");
}
finally
{
    try{if(File.Exists(pairCatalogPath))File.Delete(pairCatalogPath);}catch{}
    try{if(File.Exists(pairVideoPath))File.Delete(pairVideoPath);}catch{}
}
Check(AutosaveStore.DeleteAll()==0,"deleting all autosaves twice is harmless");
var savedGame=Path.Combine(Path.GetTempPath(),$"kept-game-{Guid.NewGuid():N}.spg");
auto.Save(savedGame);
AutosaveStore.Save(auto,startNewPoint:true);
AutosaveStore.DeleteAll();
Check(File.Exists(savedGame)&&AutosaveStore.List().Count==0,"deleting autosaves leaves a saved .spg game alone");
try{File.Delete(savedGame);}catch{}}finally{AutosaveStore.UseFolder(null);try{Directory.Delete(autosaveFolder,true);}catch{}}
var liveTick=new GameEngine();liveTick.NewGame("basketball");var tickNotified=0;liveTick.Changed+=()=>tickNotified++;Thread.Sleep(1100);liveTick.Tick();Check(tickNotified==0,"idle ticks do not notify the UI when no clock is running");

// ---------- team identity: name, abbreviation, logo and palette ----------
var identityEngine=new GameEngine();identityEngine.NewGame("football");
identityEngine.SetTeamIdentity(false,"Rovers FC","RFC",@"C:\logos\rovers.png","#FFAA1122","#FF223344",null,"4-2","21","2-2");
Check(identityEngine.State.AwayRecordDisplay=="4-2 (2-2)"&&identityEngine.State.AwayRanking=="#21"&&ScoreboardTemplates.Bind("{{AWAY_RECORD}} / {{AWAY_RANKING}}",identityEngine.State)=="4-2 / #21","a team record prints just the regular record by default, with the ranking");
Check(ScoreboardTemplates.Bind("{{AWAY_RECORD}}",identityEngine.State)=="4-2","a record item prints no division record in parentheses by default");
Check(ScoreboardTemplates.Bind("{{AWAY_RECORD}}",identityEngine.State,recordIncludesDivision:true)=="4-2 (2-2)","an element can opt into the division record in parentheses");
Check(identityEngine.State.AwayTeam=="Rovers FC"&&identityEngine.State.AwayAbbreviation=="RFC"&&identityEngine.State.AwayLogoPath!.EndsWith("rovers.png",StringComparison.OrdinalIgnoreCase)&&identityEngine.State.ColorFor(ScorebugColorSource.AwayPrimary)=="#FFAA1122","team details save the name, abbreviation, logo and colors");
var identityTarget=new GameEngine();identityTarget.LoadFromState(identityEngine.CloneState());
identityEngine.SetTeamIdentity(true,"Home Town","HT",null,"#FF010203","#FF040506");
identityTarget.UpdateLiveScoreClock(identityEngine.State);
Check(identityTarget.State.HomePrimaryColor=="#FF010203"&&identityTarget.State.AwayTeam=="Rovers FC"&&identityTarget.State.AwayLogoPath is not null,"team details publish live like the score and team names");
identityEngine.SetTeamIdentity(true,"Home Town","HT",null,"not-a-color","#FF040506");
Check(identityEngine.State.HomePrimaryColor.StartsWith('#')&&identityEngine.State.HomePrimaryColor.Length is 7 or 9,"an invalid team color never reaches the graphic");
Check(identityEngine.State.ColorFor(ScorebugColorSource.Custom) is null&&identityEngine.State.LogoFor(ScorebugLogoSide.None) is null,"a custom color and no logo resolve to the element's own values");
identityEngine.SetDivisionGame(true);Check(identityEngine.State.DivisionGame,"a game can be marked as a division game");
var photoRoster=Roster.Create("Photos");var photoPlayer=photoRoster.AddPlayer();photoPlayer.Name="Alex Smith";photoPlayer.PhotoPath=@"C:\photos\alex.png";var photoSelection=SelectedPlayer.From(photoRoster,photoPlayer);Check(photoSelection.PhotoPath.EndsWith("alex.png",StringComparison.OrdinalIgnoreCase),"selecting a player carries their uploaded portrait to the graphic");
var photoLayoutPath=Path.Combine(Path.GetTempPath(),$"photo-layout-{Guid.NewGuid():N}.json");try{var photoCatalog=new ScorebugCatalog(photoLayoutPath);photoCatalog.Update(layout=>layout.Elements.Add(new ScorebugElement{Name="Portrait",Kind=ScorebugElementKind.Image,PlayerPhotoSide=ScorebugPlayerPhotoSide.Home}));Check(new ScorebugCatalog(photoLayoutPath).Layout.Elements[^1].PlayerPhotoSide==ScorebugPlayerPhotoSide.Home,"a player-photo element survives a studio save");}finally{if(File.Exists(photoLayoutPath))File.Delete(photoLayoutPath);}

// ---------- layouts: several scorebugs in one game, one on air at a time ----------
var layoutsPath=Path.Combine(Path.GetTempPath(),$"layouts-{Guid.NewGuid():N}.json");
try
{
    var layouts=new ScorebugCatalog(layoutsPath);
    Check(layouts.Layouts.Count==1&&layouts.Layout.Elements.Count>=8,"a fresh catalog opens with the default layout");
    var second=layouts.AddLayout("Slideshow");
    layouts.Update(layout=>{layout.Elements.Clear();layout.Elements.Add(new ScorebugElement{Name="Slide",Content="SECOND LAYOUT",X=20,Y=30,Width=600,Height=90});});
    Check(layouts.Layout.Name=="Slideshow"&&layouts.Layout.Elements.Count==1,"a new layout holds its own artwork");
    layouts.PublishLayout();
    layouts.SelectLayout(0);
    Check(layouts.ActiveIndex==0&&layouts.PublishedIndex==second,"switching the preview leaves the on-air layout alone until it is published");
    var reloadedLayouts=new ScorebugCatalog(layoutsPath);
    Check(reloadedLayouts.Layouts.Count==2&&reloadedLayouts.Layouts[1].Name=="Slideshow"&&reloadedLayouts.PublishedIndex==1,"layouts and the published choice persist in scorebug.json");
    var copy=reloadedLayouts.AddLayout("Copy",copyActive:true);
    Check(reloadedLayouts.Layouts[copy].Elements[0].Id!=reloadedLayouts.Layouts[1].Elements[0].Id,"a duplicated layout edits independently of the original");
    Check(reloadedLayouts.RemoveLayout(copy)&&reloadedLayouts.Layouts.Count==2,"a layout can be deleted");
}
finally{if(File.Exists(layoutsPath))File.Delete(layoutsPath);}
var lastLayoutPath=Path.Combine(Path.GetTempPath(),$"last-layout-{Guid.NewGuid():N}.json");
try{var single=new ScorebugCatalog(lastLayoutPath);Check(!single.RemoveLayout(0),"the last layout cannot be deleted");}finally{if(File.Exists(lastLayoutPath))File.Delete(lastLayoutPath);}
var legacyLayoutPath=Path.Combine(Path.GetTempPath(),$"legacy-layout-{Guid.NewGuid():N}.json");
try
{
    File.WriteAllText(legacyLayoutPath,JsonSerializer.Serialize(ScorebugLayout.Default()));
    var migrated=new ScorebugCatalog(legacyLayoutPath);
    Check(migrated.Layouts.Count==1&&migrated.Layouts[0].Elements.Count>=8,"an older single-layout file becomes the first layout");
}
finally{if(File.Exists(legacyLayoutPath))File.Delete(legacyLayoutPath);}

// ---------- displays: independent screens, each with its own layouts and a link between them ----------
var displaysPath=Path.Combine(Path.GetTempPath(),$"displays-{Guid.NewGuid():N}.json");
try
{
    var displays=new ScorebugCatalog(displaysPath);
    var program=displays.Displays[0];
    Check(displays.Displays.Count==1&&displays.Displays[0].Layouts.Count==1,"a fresh game starts with one display and one layout");
    var lowerIndex=displays.AddDisplay("Lower thirds");
    var lower=displays.Displays[lowerIndex];
    Check(displays.ActiveDisplayIndex==lowerIndex&&lower.Layouts.Count==1&&lower.Layouts[0].Elements.Count==0,"a new display starts blank and becomes the one being designed");
    displays.AddLayout("Interview");
    var interview=displays.Layout;
    displays.SelectDisplay(0);
    displays.PublishLayout(program.Id,0);
    displays.PublishLayout(lower.Id,1);
    Check(displays.IsPublished(lower.Id,1)&&displays.IsPublished(program.Id,0),"each display publishes its own layout");
    Check(displays.PublishedLayoutOf(lower.Id).Name=="Interview"&&displays.PublishedLayoutOf(program.Id).Name=="Broadcast Classic","two displays can be on air with different layouts");
    displays.SetLink(program.Id,0,lower.Id,interview.Id);
    Check(displays.LinkTarget(program.Id,0) is { } link&&link.DisplayId==lower.Id&&link.LayoutIndex==1,"a layout can link to a layout on another display");
    displays.SetLink(program.Id,0,program.Id,interview.Id);
    Check(displays.LinkTarget(program.Id,0) is null,"a layout cannot link to its own display");
    displays.SetLink(program.Id,0,lower.Id,interview.Id);
    displays.PublishLayout(lower.Id,0);
    var linkedTake=new StoryboardScene{Name="Linked take",LayoutId=program.Layouts[0].Id,Transition=LayoutTransition.Wipe,TransitionSeconds=0.75};
    Check(displays.PublishStoryboardScene(linkedTake)
        &&displays.Displays[0].PublishedIndex==0&&displays.Displays[1].PublishedIndex==1
        &&displays.Displays[0].Layouts[0].PublishedMotion?.Transition==LayoutTransition.Wipe
        &&displays.Displays[1].Layouts[1].PublishedMotion?.Transition==LayoutTransition.Wipe
        &&Math.Abs((displays.Displays[1].Layouts[1].PublishedMotion?.Seconds??0)-0.75)<0.001,
        "taking a linked layout publishes the linked layout on the other display with the same transition");
    displays.PublishLayout(lower.Id,0);
    Check(displays.PublishStoryboardScene(new StoryboardScene{LayoutId=program.Layouts[0].Id,Transition=LayoutTransition.Cut,TransitionSeconds=0},followLinks:false)
        &&displays.Displays[1].PublishedIndex==0,
        "a storyboard take can skip linked layouts when asked");
    var reopened=new ScorebugCatalog(displaysPath);
    Check(reopened.Displays.Count==2&&reopened.LinkTarget(reopened.Displays[0].Id,0) is not null,"displays and layout links persist in scorebug.json");
    reopened.SelectDisplay(0);
    Check(reopened.RemoveLayout(0)==false&&reopened.Layouts.Count==1,"the last layout on a display cannot be deleted");
    // Layouts can move between displays, or be copied with an independent identity.
    var lowerId=reopened.Displays[1].Id;
    var sourceIds=reopened.Layouts[0].Elements.Select(element=>element.Id).ToArray();
    var copiedIndex=reopened.CopyLayoutToDisplay(0,lowerId);
    var copiedLayout=reopened.Displays[1].Layouts[copiedIndex];
    Check(copiedIndex>=0&&copiedLayout.Name.EndsWith("copy")&&copiedLayout.Elements.Select(element=>element.Id).SequenceEqual(sourceIds)==false,"copying a layout to another display makes an independent copy");
    Check(reopened.Layouts.Count==1,"copying a layout leaves the display it came from untouched");
    reopened.SelectDisplay(1);
    var movedCountBefore=reopened.Layouts.Count;
    Check(reopened.MoveLayoutToDisplay(copiedIndex,reopened.Displays[0].Id),"a layout can be moved to another display");
    Check(reopened.Layouts.Count==movedCountBefore-1&&reopened.ActiveDisplayIndex==0&&reopened.Layouts.Count==2&&reopened.Layouts[1].Id==copiedLayout.Id,"the moved layout joins the target display and stays in view");
    // A move keeps the display being edited on the target, so select the source again each time.
    while(reopened.Displays[1].Layouts.Count>1)
    {
        reopened.SelectDisplay(1);
        reopened.MoveLayoutToDisplay(0,reopened.Displays[0].Id);
    }
    reopened.SelectDisplay(1);
    Check(!reopened.MoveLayoutToDisplay(0,reopened.Displays[0].Id),"a display cannot give away its last layout");
    reopened.RemoveDisplay(1);
    Check(reopened.Displays.Count==1&&reopened.Displays[0].Layouts[0].LinkDisplayId is null,"removing a display clears the links that pointed at it");
    reopened.ResetToDefault();
    Check(reopened.Displays.Count==1&&reopened.Displays[0].Layouts.Count==1,"a new game resets back to one display");
}
finally{if(File.Exists(displaysPath))File.Delete(displaysPath);}

// ---------- live layouts: a layout inside another, still playing ----------
var nestedPath=Path.Combine(Path.GetTempPath(),$"live-layout-{Guid.NewGuid():N}.json");
try
{
    var nested=new ScorebugCatalog(nestedPath);
    var sourceLayoutId=nested.Layout.Id;
    nested.AddLayout("Live host");
    var hostLayoutId=nested.Layout.Id;
    nested.Update(layout=>{
        layout.Elements.Clear();
        layout.Elements.Add(new ScorebugElement{Name="Live feed",Kind=ScorebugElementKind.Layout,Content="",NestedLayoutId=sourceLayoutId,NestedPreserveAspect=false,X=80,Y=60,Width=720,Height=405});
    });
    Check(nested.Layout.Name=="Live host"&&nested.Layout.Elements.Single().NestedLayoutId==sourceLayoutId,"a layout can hold another layout as a live feed");
    var nestedReloaded=new ScorebugCatalog(nestedPath);
    var loadedHost=nestedReloaded.Displays[0].Layouts.Single(layout=>layout.Id==hostLayoutId);
    var loadedFeed=loadedHost.Elements.Single(element=>element.Kind==ScorebugElementKind.Layout);
    Check(loadedFeed.NestedLayoutId==sourceLayoutId&&!loadedFeed.NestedPreserveAspect&&loadedFeed.Width==720&&loadedFeed.Height==405,"a live layout keeps its source and fit mode across a save");
    Check(!nestedReloaded.WouldCreateLayoutCycle(hostLayoutId,sourceLayoutId),"the catalog allows a feed that points at another layout");
    Check(nestedReloaded.WouldCreateLayoutCycle(sourceLayoutId,hostLayoutId),"the catalog detects a feed that would close a loop");
    var sourceIndex=nestedReloaded.Displays[0].Layouts.FindIndex(layout=>layout.Id==sourceLayoutId);
    nestedReloaded.SelectLayout(sourceIndex);
    nestedReloaded.Update(layout=>layout.Elements.Add(new ScorebugElement{Name="Loop",Kind=ScorebugElementKind.Layout,Content="",NestedLayoutId=hostLayoutId}));
    Check(nestedReloaded.FindLayout(sourceLayoutId)!.Elements.Where(element=>element.Kind==ScorebugElementKind.Layout).All(element=>element.NestedLayoutId is null),"a layout cannot be put inside itself through another layout");
    nestedReloaded.Update(layout=>layout.Elements.Add(new ScorebugElement{Name="Self",Kind=ScorebugElementKind.Layout,Content="",NestedLayoutId=sourceLayoutId}));
    Check(nestedReloaded.FindLayout(sourceLayoutId)!.Elements.Where(element=>element.Kind==ScorebugElementKind.Layout).All(element=>element.NestedLayoutId is null),"a layout cannot contain itself directly");
}
finally{if(File.Exists(nestedPath))File.Delete(nestedPath);}

// ---------- display import: nested feeds keep pointing at their own copied layouts ----------
var nestedDisplayPath=Path.Combine(Path.GetTempPath(),$"nested-display-{Guid.NewGuid():N}.spd");
var nestedImportPath=Path.Combine(Path.GetTempPath(),$"nested-import-{Guid.NewGuid():N}.json");
try
{
    var shared=new ScorebugCatalog(Path.Combine(Path.GetTempPath(),$"nested-shared-{Guid.NewGuid():N}.json"));
    var originalHostId=shared.Layout.Id;
    shared.AddLayout("Embedded source");
    var originalNestedId=shared.Layout.Id;
    shared.SelectLayout(0);
    shared.Update(layout=>{layout.Elements.Clear();layout.Elements.Add(new ScorebugElement{Name="Imported feed",Kind=ScorebugElementKind.Layout,Content="",NestedLayoutId=originalNestedId});});
    var receiving=new ScorebugCatalog(nestedImportPath);
    var importedIndex=receiving.ImportDisplay(shared.ActiveDisplay,"Imported live display");
    var imported=receiving.Displays[importedIndex];
    var importedHost=imported.Layouts[0];
    var importedNested=imported.Layouts[1];
    var importedFeed=importedHost.Elements.Single(element=>element.Kind==ScorebugElementKind.Layout);
    Check(importedFeed.NestedLayoutId==importedNested.Id&&importedFeed.NestedLayoutId!=originalNestedId,"importing a display remaps a live feed to the copied layout");
    Check(importedHost.Id!=originalHostId&&importedNested.Id!=originalNestedId,"an imported display gives its layouts independent identities");
    var reopenedImport=new ScorebugCatalog(nestedImportPath);
    var savedDisplay=reopenedImport.Displays.Single(display=>display.Name=="Imported live display");
    Check(savedDisplay.Layouts[0].Elements.Single(element=>element.Kind==ScorebugElementKind.Layout).NestedLayoutId==savedDisplay.Layouts[1].Id,"the remapped live feed survives a reload");
    var singleIndex=receiving.ImportLayout(shared.ActiveDisplay.Layouts[0],"Single live layout");
    Check(receiving.Layouts[singleIndex].Elements.Where(element=>element.Kind==ScorebugElementKind.Layout).All(element=>element.NestedLayoutId is null),"a single-layout import drops a source that did not travel with it");
}
finally
{
    if(File.Exists(nestedDisplayPath))File.Delete(nestedDisplayPath);
    if(File.Exists(nestedImportPath))File.Delete(nestedImportPath);
}

// ---------- video elements: preserved aspect, own audio output ----------
var videoPath=Path.Combine(Path.GetTempPath(),$"video-element-{Guid.NewGuid():N}.json");
try
{
    var video=new ScorebugCatalog(videoPath);
    video.Update(layout=>layout.Elements.Add(new ScorebugElement
    {
        Name="Ad",Kind=ScorebugElementKind.Video,MediaTag="Ads",PreserveVideoAspect=true,
        VideoAspect=4.0/3.0,Width=800,Height=600,AudioDevice="speaker-two",
        VideoCropLeft=0.1,VideoCropTop=0.2,VideoCropRight=0.3,VideoCropBottom=0.15,
        ChromaKeyColor="#FF00FF00",ChromaKeyTolerance=0.11
    }));
    var reopenedVideo=new ScorebugCatalog(videoPath);
    var ad=reopenedVideo.Layout.Elements.First(x=>x.Kind==ScorebugElementKind.Video);
    Check(ad.PreserveVideoAspect&&Math.Abs(ad.VideoAspect-4.0/3.0)<0.001&&ad.AudioDevice=="speaker-two","a video element keeps its preserved aspect ratio and its own audio output");
    Check(ad.ChromaKeyColor=="#FF00FF00"&&Math.Abs(ad.ChromaKeyTolerance-0.11)<0.001,"a video element keeps its chroma key color and tolerance across a save");
    video.Update(layout=>
    {
        var element=layout.Elements.First(x=>x.Kind==ScorebugElementKind.Video);
        element.ChromaKeyColor="";
        element.ChromaKeys=[new ChromaKeySpec{Color="#FF00B140",Tolerance=0.2},new ChromaKeySpec{Color="#FF0000FF",Tolerance=0.35}];
    });
    var multiKeyed=new ScorebugCatalog(videoPath).Layout.Elements.First(x=>x.Kind==ScorebugElementKind.Video);
    Check(multiKeyed.ChromaKeys.Count==2&&multiKeyed.ChromaKeys[0].Color=="#FF00B140"
        &&Math.Abs(multiKeyed.ChromaKeys[1].Tolerance-0.35)<0.001
        &&multiKeyed.ChromaKeyColor=="#FF00B140",
        "a video box keeps several chroma keys and mirrors the first one for older files");
    Check(Math.Abs(ad.VideoCropLeft-0.1)<0.001&&Math.Abs(ad.VideoCropTop-0.2)<0.001
        &&Math.Abs(ad.VideoCropRight-0.3)<0.001&&Math.Abs(ad.VideoCropBottom-0.15)<0.001,
        "a video element keeps its four-edge crop across a save");
}
finally{if(File.Exists(videoPath))File.Delete(videoPath);}

// ---------- macro buttons: ordered steps save with the game ----------
var macroPath=Path.Combine(Path.GetTempPath(),$"macros-{Guid.NewGuid():N}.spg");
try
{
    var macroEngine=new GameEngine();macroEngine.NewGame("football");
    macroEngine.StoreMacros([new SavedMacro
    {
        Label="Kickoff",
        Color="#FF6B6B",
        Row=2,
        Column=3,
        Actions=[
            new MacroAction{Kind=MacroActionKind.Score,Home=true,Amount=3},
            new MacroAction{Kind=MacroActionKind.SetDown,Value=1},
            new MacroAction{Kind=MacroActionKind.SetTimeouts,Home=false,Value=2},
            new MacroAction{Kind=MacroActionKind.PlayVideo,Path=@"C:\media\intro.mp4"},
            new MacroAction{Kind=MacroActionKind.Control,Path="output.publish",Label="Output · Update Output"},
            new MacroAction{Kind=MacroActionKind.SportValue,Path="football.firstdowns.home",Value=4,Label="Home 1st downs"},
            new MacroAction{Kind=MacroActionKind.CustomValue,Path="stat-id",Value=7,Label="Turnovers"},
            new MacroAction{Kind=MacroActionKind.PutOnAir,Path=@"C:\media\halftime.mp4",Label="Halftime"},
            new MacroAction{Kind=MacroActionKind.SwitchLayout,DisplayId="display-1",Path="layout-2",Label="Halftime board"},
            new MacroAction{Kind=MacroActionKind.PenaltyFlag,Home=false,Path="Offside",Value=1}
        ]
    }]);
    macroEngine.State.MacroPages=2;
    macroEngine.State.Macros[0].Page=1;
    macroEngine.State.Macros[0].Actions[4].BypassOutput=true;
    macroEngine.SetGameName("Friday Night Lights");
    File.WriteAllText(macroPath,GameFiles.Serialize(macroEngine.State,null));
    var (loadedMacros,_)=GameFiles.Read(macroPath);
    var macro=loadedMacros.Macros.Single();
    Check(loadedMacros.GameName=="Friday Night Lights","a game name survives a game save");
    Check(macro.Label=="Kickoff"&&macro.Color=="#FF6B6B"&&macro.Actions.Count==10,"macro buttons, their color and every step survive a game save");
    Check(macro.Row==2&&macro.Column==3&&macro.Page==1&&loadedMacros.MacroPages==2,
        "a macro's board cell, page and the page count survive a game save");
    Check(!macro.Actions[0].BypassOutput&&macro.Actions[4].BypassOutput,
        "a macro step's bypass-output choice survives a game save");
    Check(!macroEngine.MacroOutputHold,"macro live output is not held before a held step");
    macroEngine.HoldMacroOutput();
    Check(macroEngine.MacroOutputHold,"a macro step can hold live output until Update Output");
    macroEngine.ClearMacroOutputHold();
    Check(!macroEngine.MacroOutputHold,"pressing Update Output releases the macro output hold");
    Check(macro.Actions[0].Kind==MacroActionKind.Score&&macro.Actions[1].Kind==MacroActionKind.SetDown
        &&macro.Actions[2].Kind==MacroActionKind.SetTimeouts&&macro.Actions[3].Kind==MacroActionKind.PlayVideo,
        "macro steps keep their order across a game save");
    Check(macro.Actions[4].Kind==MacroActionKind.Control&&macro.Actions[4].Path=="output.publish"
        &&macro.Actions[5].Kind==MacroActionKind.SportValue&&macro.Actions[5].Value==4
        &&macro.Actions[6].Kind==MacroActionKind.CustomValue&&macro.Actions[6].Label=="Turnovers",
        "console, sport-value and custom-value steps keep their targets across a save");
    Check(macro.Actions[7].Kind==MacroActionKind.PutOnAir&&macro.Actions[7].Label=="Halftime"
        &&macro.Actions[8].Kind==MacroActionKind.SwitchLayout&&macro.Actions[8].DisplayId=="display-1"
        &&macro.Actions[8].Path=="layout-2"&&macro.Actions[9].Kind==MacroActionKind.PenaltyFlag
        &&macro.Actions[9].Path=="Offside"&&macro.Actions[9].Value==1,
        "media-on-air, layout-switch and penalty-flag steps keep their targets across a save");
    Check(new MacroAction{Kind=MacroActionKind.SetGameClock,Value=754}.Summary=="Game Clock 12:34",
        "a game-clock macro step is described as MM:SS");
}
finally{if(File.Exists(macroPath))File.Delete(macroPath);}

// ---------- detailed macro steps: clocks, levels, ticker headlines, chains and notes ----------
var detailPath=Path.Combine(Path.GetTempPath(),$"macro-detail-{Guid.NewGuid():N}.spg");
try
{
    var detailEngine=new GameEngine();detailEngine.NewGame("football");
    var chain=new SavedMacro{Label="Chain target",Actions=[new MacroAction{Kind=MacroActionKind.Score,Home=false,Amount=2}]};
    detailEngine.StoreMacros([chain,new SavedMacro{Label="Detailed",Actions=[
        new MacroAction{Kind=MacroActionKind.Note,Text="  Timeout routine  "},
        new MacroAction{Kind=MacroActionKind.ClockControl,Path="play",Value=1,Amount=25},
        new MacroAction{Kind=MacroActionKind.ClockMessage,Value=1},
        new MacroAction{Kind=MacroActionKind.MediaVolume,Path=@"C:\media\theme.mp3",Label="Theme",Value=35},
        new MacroAction{Kind=MacroActionKind.MediaVolume,Path=@"C:\media\arena.wav",Label="Arena bus",Mute=true,Muted=true},
        new MacroAction{Kind=MacroActionKind.TickerNews,Text="Home wins|Next game Friday"},
        new MacroAction{Kind=MacroActionKind.RunMacro,Path=chain.Id,Label=chain.Label}
    ]}]);
    File.WriteAllText(detailPath,GameFiles.Serialize(detailEngine.State,null));
    var (detailLoaded,_)=GameFiles.Read(detailPath);
    var detailed=detailLoaded.Macros.Single(m=>m.Label=="Detailed");
    Check(detailed.Actions.Count==7,"every detailed macro step survives a game save");
    Check(detailed.Actions[0].Kind==MacroActionKind.Note&&detailed.Actions[0].Text=="Timeout routine",
        "a note heading keeps its text and is trimmed");
    Check(detailed.Actions[0].Summary=="▸ Timeout routine","a note heading reads as a heading in the step list");
    Check(detailed.Actions[1].Kind==MacroActionKind.ClockControl&&detailed.Actions[1].Path=="play"
        &&detailed.Actions[1].Value==1&&detailed.Actions[1].Amount==25,
        "a clock step keeps its clock, action and reset seconds");
    Check(detailed.Actions[1].Summary=="Play clock · stop","a clock step reads as the clock and the action");
    Check(detailed.Actions[2].Summary=="Clock message · Final","a clock-message step reads as Final");
    Check(detailed.Actions[3].Kind==MacroActionKind.MediaVolume&&detailed.Actions[3].Value==35&&!detailed.Actions[3].Mute,
        "a level step keeps its percentage");
    Check(detailed.Actions[3].Summary=="Level 35% · Theme","a level step reads as its percentage and item");
    Check(detailed.Actions[4].Mute&&detailed.Actions[4].Muted&&detailed.Actions[4].Summary=="Mute · Arena bus",
        "a mute step keeps mute on and reads as Mute");
    Check(detailed.Actions[5].Kind==MacroActionKind.TickerNews&&detailed.Actions[5].Text=="Home wins|Next game Friday"
        &&detailed.Actions[5].Summary=="Ticker headlines · 2 lines",
        "a ticker step keeps its headlines and counts them");
    Check(detailed.Actions[6].Kind==MacroActionKind.RunMacro&&detailed.Actions[6].Path==chain.Id
        &&detailed.Actions[6].Summary=="Run macro · Chain target","a chained macro step keeps its target");
    var longNote=new MacroAction{Kind=MacroActionKind.Note,Text=new string('x',500)};longNote.Normalize();
    Check(longNote.Text.Length==400,"a note's text is capped so a step list stays readable");
}
finally{if(File.Exists(detailPath))File.Delete(detailPath);}

// ---------- typography, text transitions and team color slots ----------
var styledPath=Path.Combine(Path.GetTempPath(),$"styled-{Guid.NewGuid():N}.json");
try
{
    var styledCatalog=new ScorebugCatalog(styledPath);
    styledCatalog.Update(layout=>
    {
        layout.Elements.Clear();
        layout.Elements.Add(new ScorebugElement
        {
            Name="Styled",FontFamily="Georgia",Bold=false,Italic=true,Underline=true,StrikeThrough=true,
            Transition=ScorebugTransition.WheelUp,ForegroundSource=ScorebugColorSource.AwayPrimary,BackgroundSource=ScorebugColorSource.HomeSecondary
        });
    });
    var styledReloaded=new ScorebugCatalog(styledPath);
    var savedStyle=styledReloaded.Layout.Elements.Single();
    Check(savedStyle.FontFamily=="Georgia"&&!savedStyle.Bold&&savedStyle.Italic&&savedStyle.Underline&&savedStyle.StrikeThrough,"font family, bold, italic, underline and strike persist in the layout");
    Check(savedStyle.Transition==ScorebugTransition.WheelUp&&savedStyle.ForegroundSource==ScorebugColorSource.AwayPrimary&&savedStyle.BackgroundSource==ScorebugColorSource.HomeSecondary,"the text transition and team color slots persist in the layout");
}
finally{if(File.Exists(styledPath))File.Delete(styledPath);}
Check(Enum.GetValues<ScorebugTransition>().Length>=10&&Enum.GetValues<ScorebugColorSource>().Length==5,"there are at least ten value animations and five color sources");
// A picture can be shot against more than one backdrop, so a clip carries a list of keys.
var mergedKeys=ChromaKeySpec.NormalizeAll(
    [new ChromaKeySpec{Color="#00B140",Tolerance=0.2},new ChromaKeySpec{Color="00B140",Tolerance=0.4},new ChromaKeySpec{Color="nope",Tolerance=0.5}],
    "#0000FF",0.2);
Check(mergedKeys.Count==2&&Math.Abs(mergedKeys[0].Tolerance-0.4)<0.001&&mergedKeys[1].Color=="#0000FF",
    "several chroma keys merge duplicates, accept a bare hex and drop an unusable color");
Check(ChromaKeySpec.NormalizeAll([new ChromaKeySpec{Color="#00B140",Tolerance=0}],"",0.16).Count==0,
    "a key row at zero tolerance is the off switch, not a color that still disappears");
Check(Enum.GetValues<ScorebugTransition>().Contains(ScorebugTransition.HoldSwap)&&Math.Abs(new ScorebugElement().TransitionHoldSeconds-0.6)<0.001,
    "a value can disappear, wait and reappear, with a hold of its own");
Check(Enum.GetValues<ScorebugTransition>().Contains(ScorebugTransition.HoldCut)
    &&Enum.GetValues<ScorebugTransition>().Count(transition=>transition is ScorebugTransition.HoldSwap or ScorebugTransition.HoldCut)==2,
    "the empty beat is offered twice: a cut version and a fade version");

// ---------- rotation, borders and a configurable transition speed ----------
var decorPath=Path.Combine(Path.GetTempPath(),$"decor-{Guid.NewGuid():N}.json");
try
{
    var decor=new ScorebugCatalog(decorPath);
    decor.Update(layout=>layout.Elements.Add(new ScorebugElement
    {
        Name="Slanted",Rotation=-7.5,BorderThickness=3,BorderColor="#FF00FF00",
        BorderSource=ScorebugColorSource.AwaySecondary,TransitionSeconds=2.4,
        Transition=ScorebugTransition.JumpFlip,TransitionShrink=0.55,TransitionJumpHeight=88,
        TransitionJumpDirection=ScorebugJumpDirection.DownToUp
    }));
    var reloadedDecor=new ScorebugCatalog(decorPath).Layout.Elements[^1];
    Check(reloadedDecor.Rotation==-7.5&&reloadedDecor.BorderThickness==3&&reloadedDecor.BorderColor=="#FF00FF00"&&reloadedDecor.BorderSource==ScorebugColorSource.AwaySecondary&&reloadedDecor.TransitionSeconds==2.4,"rotation, border and transition speed persist in the layout");
    Check(reloadedDecor.Transition==ScorebugTransition.JumpFlip&&Math.Abs(reloadedDecor.TransitionShrink-0.55)<0.001
        &&Math.Abs(reloadedDecor.TransitionJumpHeight-88)<0.001
        &&reloadedDecor.TransitionJumpDirection==ScorebugJumpDirection.DownToUp,
        "shrink amount, jump height and jump direction persist in the layout");
    decor.Update(layout=>{layout.Elements[^1].Rotation=900;layout.Elements[^1].TransitionSeconds=9;layout.Elements[^1].BorderThickness=90;});
    var clampedDecor=new ScorebugCatalog(decorPath).Layout.Elements[^1];
    Check(clampedDecor.Rotation==360&&clampedDecor.TransitionSeconds==5&&clampedDecor.BorderThickness==40,"rotation, transition speed and border width are clamped to safe ranges");
    decor.Update(layout=>{layout.Elements[^1].Transition=ScorebugTransition.HoldSwap;layout.Elements[^1].TransitionHoldSeconds=99;});
    var holdDecor=new ScorebugCatalog(decorPath).Layout.Elements[^1];
    Check(holdDecor.Transition==ScorebugTransition.HoldSwap&&Math.Abs(holdDecor.TransitionHoldSeconds-30)<0.001,
        "a hold crossing persists and its wait is capped at thirty seconds");
}
finally{if(File.Exists(decorPath))File.Delete(decorPath);}

// ---------- play clock reaches and prints zero ----------
var playClock=new GameEngine();playClock.NewGame("football");
playClock.SetPlayClock(2);playClock.TogglePlayClock();Thread.Sleep(1150);playClock.Tick();
Check(playClock.State.PlayClockSeconds<=1&&playClock.State.PlayClockRunning,"the play clock counts down while it runs");
Thread.Sleep(1250);playClock.Tick();
Check(playClock.State.PlayClockSeconds==0&&!playClock.State.PlayClockRunning,"the play clock reaches zero and stops there");
Check(ScoreboardTemplates.Bind("{{PLAY_CLOCK}}",playClock.State)=="0","the graphic prints zero when the play clock expires");
// Pausing must bank the time since the last tick. It used to throw it away, so every stop and
// start quietly handed the clock a little time back — the operator's "pause adds time" report.
var pauseClock=new GameEngine();pauseClock.NewGame("football");
pauseClock.SetClock(44);pauseClock.SetPlayClock(40);
pauseClock.ToggleClock();pauseClock.TogglePlayClock();
Thread.Sleep(1100);
pauseClock.ToggleClock();pauseClock.TogglePlayClock();
var paused=pauseClock.State.ClockSeconds; var pausedPlay=pauseClock.State.PlayClockSeconds;
Check(paused==43&&pausedPlay==39&&!pauseClock.State.ClockRunning&&!pauseClock.State.PlayClockRunning,
    "stopping a clock banks the time since the last tick instead of handing it back");
// The stopped clock holds still, and resuming continues from that fraction rather than waiting a
// fresh second: the last 0.9 s of the second should be what is left to play.
Thread.Sleep(400);pauseClock.Tick();
Check(pauseClock.State.ClockSeconds==paused&&pauseClock.State.PlayClockSeconds==pausedPlay,
    "a stopped clock holds its value while the show waits");
var resumeAt=DateTime.UtcNow;pauseClock.ToggleClock();pauseClock.TogglePlayClock();
while(pauseClock.State.ClockSeconds==paused&&(DateTime.UtcNow-resumeAt).TotalSeconds<2)
{pauseClock.Tick();Thread.Sleep(10);}
var resumeWait=(DateTime.UtcNow-resumeAt).TotalSeconds;
Check(resumeWait>0.6&&resumeWait<0.98,"a resumed clock does not add a fresh second");
pauseClock.ToggleClock();pauseClock.TogglePlayClock();
var carryClock=new GameEngine();carryClock.NewGame("football");
carryClock.SetClock(44);carryClock.SetPlayClock(40);
carryClock.ToggleClock();carryClock.TogglePlayClock();
Thread.Sleep(300);carryClock.Tick();
carryClock.ToggleClock();carryClock.TogglePlayClock();
Check(carryClock.State.ClockSeconds==44&&carryClock.State.PlayClockSeconds==40,
    "a paused clock keeps its displayed value while holding the elapsed fraction");
Thread.Sleep(350);
carryClock.ToggleClock();carryClock.TogglePlayClock();
Thread.Sleep(850);carryClock.Tick();
Check(carryClock.State.ClockSeconds==43&&carryClock.State.PlayClockSeconds==39,
    "resuming a clock keeps its sub-second time so the next change happens when it is due");

// ---------- rosters, player stats and the selected player on the graphic ----------
var rosterPath=Path.Combine(Path.GetTempPath(),$"rosters-{Guid.NewGuid():N}.json");
RosterStore.UsePath(rosterPath);
try
{
    var book=RosterStore.Book;
    var home=RosterStore.Book.Add("Home squad");
    var away=RosterStore.Book.Add("Visitors squad");
    var qb=home.AddPlayer(); qb.Number=12; qb.Name="Smith"; qb.Position="QB";
    var rb=home.AddPlayer(); rb.Number=28; rb.Name="Jones"; rb.Position="RB";
    foreach(var player in home.Players){player.SetStat("Yards",0);player.SetStat("Touchdowns",0);}
    qb.SetStat("Yards",184); qb.SetStat("Touchdowns",2);
    rb.SetStat("Yards",96); rb.SetStat("Touchdowns",1);
    var wr=away.AddPlayer(); wr.Number=7; wr.Name="Brown"; wr.Position="WR"; wr.SetStat("Yards",64);
    RosterStore.Save();
    var savedBook=new RosterBook();
    RosterStore.Reload();
    Check(RosterStore.All().Count==2&&RosterStore.Book.Find(home.Id)?.Players.Count==2&&RosterStore.Book.Find(home.Id)!.Find(qb.Id)!.Stat("yards")==184,"a roster library saves players, numbers, positions and stats to disk");
    Check(RosterStore.Book.StatNames().SequenceEqual(["Touchdowns","Yards"]),"the library collects every stat name for the studio");

    var rosterEngine=new GameEngine();
    rosterEngine.NewGame("football");
    rosterEngine.AssignRoster(true,home.Id);
    rosterEngine.AssignRoster(false,away.Id);
    Check(rosterEngine.State.HomePlayer is null&&rosterEngine.State.AwayPlayer is null,"assigning a roster leaves the graphic empty until a player is selected");
    rosterEngine.SelectPlayer(true,qb.Id);
    rosterEngine.SelectPlayer(false,wr.Id);
    Check(rosterEngine.State.HomePlayer?.Number==12&&rosterEngine.State.AwayPlayer?.Name=="Brown","selecting a player puts them on the graphic");
    Check(ScoreboardTemplates.Bind("{{PLAYER:HOME:Name}} #{{PLAYER:HOME:NUMBER}} {{PLAYER:HOME:Position}}",rosterEngine.State)=="Smith #12 QB","player tokens print the selected player's name, number and position");
    Check(ScoreboardTemplates.Bind("{{PLAYER:HOME:Yards}} yds · {{PLAYER:HOME:Touchdowns}} TD",rosterEngine.State)=="184 yds · 2 TD","player stat tokens print the selected player's stats");
    Check(ScoreboardTemplates.Bind("{{PLAYER:AWAY:stat:yards}}",rosterEngine.State)=="64","player stat tokens accept the Stat: prefix and any case");
    Check(ScoreboardTemplates.Bind("{{PLAYER:HOME:Missing}}",rosterEngine.State)==""&&ScoreboardTemplates.Bind("{{PLAYER:AWAY:Name}}",new GameEngine().State)=="","a missing stat or a side with no player renders empty");

    var beforeSelect=GameEngine.StagedSignature(rosterEngine.State);
    rosterEngine.SelectPlayer(true,rb.Id);
    Check(ScoreboardTemplates.Bind("{{PLAYER:HOME:Name}} {{PLAYER:HOME:Yards}}",rosterEngine.State)=="Jones 96","selecting another player switches every selected-player binding");
    Check(GameEngine.StagedSignature(rosterEngine.State)==beforeSelect,"a player switch does not wait for Update Output: player data publishes live");
    var livePlayerTarget=new GameEngine();
    livePlayerTarget.LoadFromState(rosterEngine.CloneState());
    rosterEngine.SelectPlayer(true,qb.Id);
    Check(livePlayerTarget.UpdateLiveScoreClock(rosterEngine.State)&&livePlayerTarget.State.HomePlayer?.Name=="Smith","live publishing carries a player switch straight to the graphic");
    rosterEngine.SelectPlayer(true,rb.Id);
    Check(rosterEngine.Undo()&&ScoreboardTemplates.Bind("{{PLAYER:HOME:Name}}",rosterEngine.State)=="Smith","a player switch can be undone");

    var liveNamesTarget=new GameEngine();
    liveNamesTarget.LoadFromState(rosterEngine.CloneState());
    rosterEngine.SetTeams("Home Squad","Visitors Squad");
    liveNamesTarget.UpdateLiveScoreClock(rosterEngine.State);
    Check(liveNamesTarget.State.HomePlayer?.Name=="Smith","renaming teams live leaves the selected players alone");

    // Editing the roster entry reaches the graphic without reselecting.
    var savedAgain=RosterStore.Book.Find(home.Id)!.Find(qb.Id)!;
    savedAgain.Name="Smithson"; savedAgain.SetStat("Yards",201);
    rosterEngine.SelectPlayer(true,qb.Id);
    rosterEngine.ReloadSelectedPlayer(true);
    Check(ScoreboardTemplates.Bind("{{PLAYER:HOME:Name}} {{PLAYER:HOME:Yards}}",rosterEngine.State)=="Smithson 201","editing a player updates the graphic without reselecting them");

    var rosterGame=Path.Combine(Path.GetTempPath(),$"roster-game-{Guid.NewGuid():N}.spg");
    rosterEngine.Save(rosterGame);
    var rosterLoaded=new GameEngine();
    rosterLoaded.Load(rosterGame);
    Check(rosterLoaded.State.HomeRosterId==home.Id&&rosterLoaded.State.AwayPlayer?.Name=="Brown"&&ScoreboardTemplates.Bind("{{PLAYER:HOME:Name}}",rosterLoaded.State)=="Smithson","a saved game keeps its rosters and selected players");
    File.Delete(rosterGame);

    rosterLoaded.NewGame("football");
    Check(rosterLoaded.State.HomePlayer is null&&rosterLoaded.State.HomeRosterId is null&&RosterStore.All().Count==2,"a new game clears the selections but keeps the roster library");
}
finally { RosterStore.UsePath(null); try { if(File.Exists(rosterPath)) File.Delete(rosterPath); } catch { } }

// ---------- custom values can hold any text ----------
var textStatEngine=new GameEngine();textStatEngine.NewGame("football");
var textStat=textStatEngine.AddStat("Penalties");
var textBefore=GameEngine.StagedSignature(textStatEngine.State);
textStatEngine.SetStatText(textStat.Id,"3rd");
Check(textStatEngine.State.Stats.First(s=>s.Id==textStat.Id).Display=="3rd"&&textStatEngine.State.Stats.First(s=>s.Id==textStat.Id).Text=="3rd","a custom value keeps free text instead of only a number");
Check(ScoreboardTemplates.Bind("{{STAT:Penalties}}",textStatEngine.State)=="3rd","a text value prints on the graphic exactly as typed");
Check(GameReport.Build(textStatEngine.State).Contains("Penalties: 3rd"),"a text value appears in the game report");
Check(GameEngine.StagedSignature(textStatEngine.State)!=textBefore,"a text value waits for Update Output like any other value");
textStatEngine.SetStatText(textStat.Id,"412");
Check(textStatEngine.State.Stats.First(s=>s.Id==textStat.Id).Value==412&&textStatEngine.State.Stats.First(s=>s.Id==textStat.Id).Text is null&&textStatEngine.State.Stats.First(s=>s.Id==textStat.Id).Display=="412","numeric text becomes the value's number again");
textStatEngine.AdjustStat(textStat.Id,1);
Check(textStatEngine.State.Stats.First(s=>s.Id==textStat.Id).Value==413&&textStatEngine.State.Stats.First(s=>s.Id==textStat.Id).IsNumber,"stepping a value works after it held text");
var textStatGame=Path.Combine(Path.GetTempPath(),$"text-stat-{Guid.NewGuid():N}.spg");
textStatEngine.SetStatText(textStat.Id,"N/A");textStatEngine.Save(textStatGame);
var textStatLoaded=new GameEngine();textStatLoaded.Load(textStatGame);
Check(ScoreboardTemplates.Bind("{{STAT:Penalties}}",textStatLoaded.State)=="N/A","a text stat persists in a saved game");
File.Delete(textStatGame);

// ---------- gradient and opacity on every studio element ----------
var gradientPath=Path.Combine(Path.GetTempPath(),$"gradient-{Guid.NewGuid():N}.json");
try
{
    var gradientCatalog=new ScorebugCatalog(gradientPath);
    gradientCatalog.Update(layout=>layout.Elements.Add(new ScorebugElement
    {
        Name="Gradient plate",BackgroundGradient=true,Background="#FF102030",BackgroundColor2="#FF405060",
        BackgroundSource2=ScorebugColorSource.AwayPrimary,GradientAngle=45,Opacity=0.6
    }));
    var gradientReloaded=new ScorebugCatalog(gradientPath).Layout.Elements[^1];
    Check(gradientReloaded.BackgroundGradient&&gradientReloaded.BackgroundColor2=="#FF405060"
        &&gradientReloaded.BackgroundSource2==ScorebugColorSource.AwayPrimary
        &&Math.Abs(gradientReloaded.GradientAngle-45)<0.001&&Math.Abs(gradientReloaded.Opacity-0.6)<0.001,
        "a gradient background and element opacity persist in the layout");
    gradientCatalog.Update(layout=>{layout.Elements[^1].GradientAngle=900;layout.Elements[^1].Opacity=3;});
    var clampedGradient=new ScorebugCatalog(gradientPath).Layout.Elements[^1];
    Check(clampedGradient.GradientAngle==360&&clampedGradient.Opacity==1,"gradient angle and opacity are clamped to safe ranges");
}
finally{if(File.Exists(gradientPath))File.Delete(gradientPath);}

// ---------- starting designs ----------
{
    var factory=ScorebugLayout.Default();
    var factoryHome=factory.Elements.First(element=>element.Name=="Home score");
    var factoryAway=factory.Elements.First(element=>element.Name=="Away score");
    Check(factoryHome.X>factoryAway.X,"the current starting template puts home on the right side of the canvas and away on the left");
    Check(ScorebugPresets.All.Any(preset=>preset.Id==ScorebugPresets.Stadium)
        &&ScorebugPresets.All.Any(preset=>preset.Id==ScorebugPresets.LowerThird),
        "new games offer scorebug and stadium-display starting templates");
    var stadium=ScorebugPresets.Build(ScorebugPresets.Stadium);
    var stadiumVideo=stadium.Elements.First(element=>element.Name=="Stadium video");
    var stadiumScore=stadium.Elements.First(element=>element.Name=="Home score");
    Check(stadium.Width==1920&&stadium.Height==1080
        &&stadiumVideo.Kind==ScorebugElementKind.Video&&stadiumVideo.X==0&&stadiumVideo.Y==0
        &&stadiumVideo.Width==1920&&stadiumVideo.Height==820
        &&stadiumScore.Y>=stadiumVideo.Y+stadiumVideo.Height
        &&stadiumScore.X>stadium.Elements.First(element=>element.Name=="Away score").X
        &&!stadium.Elements.Any(element=>(element.Content??"").Contains("ABBR",StringComparison.OrdinalIgnoreCase)),
        "the stadium template is a full-frame video board with the score strip along the bottom, home on the right and no abbreviations");
    var lower=ScorebugPresets.Build(ScorebugPresets.LowerThird);
    Check(lower.Elements.Any(element=>element.Name=="Game Clock")&&lower.Elements.Any(element=>element.Name=="Home score"),
        "the broadcast lower third template carries clocks and both scores");
    Check(!lower.Elements.Any(element=>element.Name=="Possession"),
        "the lower third carries no possession line over the picture");
    Check(ScorebugPresets.All.Any(preset=>preset.Id==ScorebugPresets.CornerBug)
        &&ScorebugPresets.All.Any(preset=>preset.Id==ScorebugPresets.TopBar)
        &&ScorebugPresets.All.Any(preset=>preset.Id==ScorebugPresets.Jumbotron),
        "new games also offer corner, top-bar and jumbotron starting designs");
    var jumbotron=ScorebugPresets.Build(ScorebugPresets.Jumbotron);
    Check(jumbotron.Width==1920&&jumbotron.Height==1080&&jumbotron.Background!="#00000000"
        &&jumbotron.Elements.Any(element=>element.Name=="Board video"&&element.Kind==ScorebugElementKind.Video),
        "the jumbotron template is an opaque full-frame board with its own video window");
    Check(ScorebugPresets.Build("not-a-template").Elements.Count==ScorebugLayout.Default().Elements.Count,
        "an unknown starting template falls back to the classic scorebug");
}

// ---------- layer lock and group ----------
{
    var layerPath=Path.Combine(Path.GetTempPath(),$"layers-{Guid.NewGuid():N}.json");
    try
    {
        var layerCatalog=new ScorebugCatalog(layerPath);
        layerCatalog.Update(layout=>
        {
            layout.Elements.Clear();
            layout.Elements.Add(new ScorebugElement{Name="Plate",Kind=ScorebugElementKind.Shape});
            layout.Elements.Add(new ScorebugElement{Name="Label"});
            var group=Guid.NewGuid().ToString("N");
            layout.Elements[0].GroupId=group;
            layout.Elements[0].Locked=true;
            layout.Elements[1].GroupId=group;
        });
        var layerReloaded=new ScorebugCatalog(layerPath).Layout.Elements;
        Check(layerReloaded[0].Locked&&layerReloaded[1].GroupId==layerReloaded[0].GroupId
            &&!layerReloaded[1].Locked&&layerReloaded[0].Locked,
            "a layer's lock and group are saved with the layout");
    }
    finally{if(File.Exists(layerPath))File.Delete(layerPath);}
}

// ---------- player stat columns arrive with the player ----------
var presetRoster=Roster.Create("Preset check");
var presetPlayer=presetRoster.AddPlayer();
var presetColumns=PlayerStatPresets.For("football");
Check(presetColumns.Contains("Passing yards")&&presetColumns.Contains("Tackles"),"each sport ships with its own player stat columns");
Check(presetRoster.EnsureColumns(presetColumns),"giving a roster its columns reports the columns it added");
Check(presetPlayer.Stats.Select(s=>s.Name).SequenceEqual(presetColumns),"a new player starts with every stat column already in place");
Check(!presetRoster.EnsureColumns(presetColumns),"adding the same columns twice changes nothing");
presetPlayer.SetStat("Tackles",7);
presetRoster.EnsureColumns(PlayerStatPresets.For("basketball"));
Check(presetPlayer.Stat("Tackles")==7&&presetPlayer.Stat("Rebounds")==0,"switching sports adds columns without losing a value");

// ---------- .spr / .spp roster and player files ----------
var exportPath=Path.Combine(Path.GetTempPath(),$"export-{Guid.NewGuid():N}.spr");
var playerPath=Path.Combine(Path.GetTempPath(),$"export-{Guid.NewGuid():N}.spp");
try
{
    var shared=Roster.Create("Shared squad");
    var one=shared.AddPlayer(); one.Number=9; one.Name="Ada"; one.Position="QB"; one.SetStat("Yards",250);
    one.MediaPaths.Add(@"C:\clips\ada-highlight.mp4"); one.MediaPaths.Add(@"C:\art\ada.png");
    var two=shared.AddPlayer(); two.Number=4; two.Name="Bea"; two.Position="WR"; two.SetStat("Yards",80);
    RosterFiles.SaveRoster(exportPath,shared);
    var readBack=RosterFiles.LoadRoster(exportPath);
    Check(readBack is not null&&readBack.Name=="Shared squad"&&readBack.Players.Count==2
        &&readBack.Players[0].Name=="Ada"&&readBack.Players[0].Position=="QB"&&readBack.Players[0].Number==9,
        "a .spr file round trips the roster and its players");
    Check(readBack!.Id!=shared.Id&&readBack.Players[0].Id!=one.Id,"an imported roster and its players get fresh ids");
    Check(readBack.Players[0].MediaPaths.Count==2&&readBack.Players[0].MediaPaths[0].EndsWith("ada-highlight.mp4"),
        "a roster carries each player's extra media assignments");
    // A shared roster says who is on the team, not what they have done: columns travel, values do not.
    Check(readBack.Players.All(p=>p.Stats.All(s=>s.Value==0&&s.Text is null)),
        "a .spr file carries no stat values");
    Check(readBack.Players[0].Stats.Any(s=>s.Name=="Yards"),"a .spr file keeps the team's stat columns");
    RosterFiles.SavePlayer(playerPath,two,"Shared squad");
    var readPlayer=RosterFiles.LoadPlayer(playerPath);
    Check(readPlayer is not null&&readPlayer.Name=="Bea"&&readPlayer.Number==4&&readPlayer.Stat("Yards")==0,
        "a .spp file round trips one player with a blank stat sheet");
    Check(RosterFiles.LoadRoster(playerPath) is null,"a player file is not mistaken for a roster file");
    File.WriteAllText(playerPath,"not a roster");
    Check(RosterFiles.LoadPlayer(playerPath) is null,"a damaged file loads as nothing instead of throwing");
}
finally
{
    if(File.Exists(exportPath))File.Delete(exportPath);
    if(File.Exists(playerPath))File.Delete(playerPath);
}

// ---------- every sport arrives with a full stat sheet ----------
foreach(var sport in SportDefinition.BuiltIns)
{
    var columns=PlayerStatPresets.For(sport.Id);
    Check(columns.Count>=20,"a sport ships with at least twenty player stat columns ("+sport.Id+" has "+columns.Count+")");
    Check(columns.Distinct(StringComparer.OrdinalIgnoreCase).Count()==columns.Count,"a sport's stat columns are unique ("+sport.Id+")");
}

// ---------- sport-specific data, and a game that carries its screens ----------
var sportData=new GameEngine();sportData.NewGame("baseball");
Check(!sportData.HasSportSpecificData(),"a fresh game carries no sport-specific data");
sportData.BaseballBall();
Check(sportData.HasSportSpecificData(),"a ball in the count counts as sport-specific data worth warning about");

var designPath=Path.Combine(Path.GetTempPath(),$"design-{Guid.NewGuid():N}.json");
var reopenedPath=Path.Combine(Path.GetTempPath(),$"design-{Guid.NewGuid():N}.json");
var gamePath=Path.Combine(Path.GetTempPath(),$"design-game-{Guid.NewGuid():N}.spg");
var legacyPath=Path.Combine(Path.GetTempPath(),$"legacy-{Guid.NewGuid():N}.spg");
try
{
    var designCatalog=new ScorebugCatalog(designPath);
    designCatalog.AddDisplay("Lower thirds");
    designCatalog.SetTransition(LayoutTransition.Zoom,1.5);
    var designEngine=new GameEngine();designEngine.NewGame("football");
    designEngine.Save(gamePath,designCatalog.ExportDocument());
    var reopened=new GameEngine();var design=reopened.Load(gamePath);
    Check(design is {Displays.Count:2},"a saved game carries every display and its layouts");
    var reopenedCatalog=new ScorebugCatalog(reopenedPath);
    reopenedCatalog.ApplyDocument(design);
    Check(reopenedCatalog.Displays.Count==2&&reopenedCatalog.Displays[1].Name=="Lower thirds"
        &&reopenedCatalog.Displays[1].Layouts[0].Transition==LayoutTransition.Zoom,"opening a game restores its layouts and their hand-over");
    designEngine.Save(legacyPath);
    Check(new GameEngine().Load(legacyPath) is null,"a game written without a design still loads, with no design to apply");
}
finally
{
    foreach(var path in new[]{gamePath,designPath,reopenedPath,legacyPath})
    {
        try{if(File.Exists(path))File.Delete(path);}catch{}
    }
}

// ---------- no player on the graphic is a choice ----------
var clearEngine=new GameEngine();clearEngine.NewGame("football");
var clearRoster=RosterStore.Book.Add("Clear check");
clearEngine.AssignRoster(true,clearRoster.Id);
var someone=clearRoster.AddPlayer();someone.Number=3;someone.Name="Someone";
clearEngine.SelectPlayer(true,someone.Id);
Check(clearEngine.State.HomePlayer?.Name=="Someone","selecting a player puts them on the graphic");
clearEngine.ClearSelectedPlayer(true);
Check(clearEngine.State.HomePlayer is null&&clearEngine.State.HomePlayerCleared,"clearing takes the player off the graphic");
clearEngine.ReloadSelectedPlayer(true);
Check(clearEngine.State.HomePlayer is null,"a cleared player stays cleared when the roster is reloaded");
clearEngine.SelectPlayer(true,someone.Id);
Check(clearEngine.State.HomePlayer?.Name=="Someone"&&!clearEngine.State.HomePlayerCleared,"selecting again puts a player back");

// ---------- layout hand-over between layouts, .spl / .spd files, and the web export ----------
var transitionPath=Path.Combine(Path.GetTempPath(),$"transition-{Guid.NewGuid():N}.json");
try
{
    var transitions=new ScorebugCatalog(transitionPath);
    Check(transitions.Layout.Transition==LayoutTransition.Cut&&transitions.Layout.TransitionSeconds==0,"a layout starts with a cut onto air");
    transitions.SetTransition(LayoutTransition.Zoom,9);
    Check(transitions.Layout.Transition==LayoutTransition.Zoom&&Math.Abs(transitions.Layout.TransitionSeconds-5)<0.001,"a layout hand-over is capped at five seconds");
    var second=transitions.AddLayout("Lower third");
    transitions.SetTransition(LayoutTransition.SlideLeft,1.2);
    Check(transitions.Layouts[second].Transition==LayoutTransition.SlideLeft,"each layout carries its own hand-over");
    Check(transitions.Layouts[0].Transition==LayoutTransition.Zoom&&Math.Abs(transitions.Layouts[0].TransitionSeconds-5)<0.001,"setting one layout's hand-over leaves the others alone");
    var reloadedTransitions=new ScorebugCatalog(transitionPath);
    Check(reloadedTransitions.Layouts[0].Transition==LayoutTransition.Zoom&&Math.Abs(reloadedTransitions.Layouts[0].TransitionSeconds-5)<0.001&&reloadedTransitions.Layouts[second].Transition==LayoutTransition.SlideLeft,"every layout keeps its own hand-over in the saved game");
    Check(Enum.GetValues<LayoutTransition>().Contains(LayoutTransition.Move),"a layout can slide moved items to their new positions");
    reloadedTransitions.SetTransition(LayoutTransition.Move,0.8);
    Check(new ScorebugCatalog(transitionPath).Layout.Transition==LayoutTransition.Move,"the move hand-over persists in the layout file");
    Check(Enum.GetValues<LayoutTransition>().Length>=5,"at least five layout hand-overs are offered");
}
finally { if(File.Exists(transitionPath))File.Delete(transitionPath); }

// ---------- touchdown and field-goal clips belong to the layout ----------
var scoreMotionPath=Path.Combine(Path.GetTempPath(),$"score-motion-{Guid.NewGuid():N}.json");
try
{
    var scoreMotion=new ScorebugCatalog(scoreMotionPath);
    var touchdownClip=MotionClip.AnimationPreset("Pulse");touchdownClip.Name="Touchdown celebration";
    var fieldGoalClip=MotionClip.AnimationPreset("Pop in");fieldGoalClip.Name="Field goal pop";
    scoreMotion.ApplyScoreAnimationToLayout(true,touchdownClip);
    scoreMotion.ApplyScoreAnimationToLayout(false,fieldGoalClip);
    var reloadedScoreMotion=new ScorebugCatalog(scoreMotionPath);
    Check(reloadedScoreMotion.Layout.TouchdownAnimation?.Name=="Touchdown celebration"
        &&reloadedScoreMotion.Layout.FieldGoalAnimation?.Name=="Field goal pop",
        "touchdown and field-goal animations persist with the layout");
    var copiedScoreMotion=reloadedScoreMotion.Layout.Copy();
    Check(copiedScoreMotion.TouchdownAnimation?.Name=="Touchdown celebration"
        &&copiedScoreMotion.FieldGoalAnimation?.Name=="Field goal pop",
        "a copied layout carries both score-event animations");
    reloadedScoreMotion.ApplyScoreAnimationToLayout(true,null);
    Check(reloadedScoreMotion.Layout.TouchdownAnimation is null&&reloadedScoreMotion.Layout.FieldGoalAnimation is not null,
        "the touchdown and field-goal animations switch off independently");
    var touchdownVideo=new ScoreVideo{Path=@"C:\\clips\\touchdown.mp4",ChromaKeyColor="#FF00B140",ChromaKeyTolerance=0.21};
    var fieldGoalVideo=new ScoreVideo{Path=@"C:\\clips\\field-goal.mp4",ChromaKeyColor="#FF2020FF",ChromaKeyTolerance=0.17};
    reloadedScoreMotion.ApplyScoreVideoToLayout(true,touchdownVideo);
    reloadedScoreMotion.ApplyScoreVideoToLayout(false,fieldGoalVideo);
    Check(reloadedScoreMotion.Layout.TouchdownVideo?.Path==touchdownVideo.Path
        &&reloadedScoreMotion.Layout.FieldGoalVideo?.Path==fieldGoalVideo.Path
        &&reloadedScoreMotion.Layout.TouchdownAnimation is null
        &&reloadedScoreMotion.Layout.FieldGoalAnimation is null,
        "score videos replace the touchdown and field-goal animations independently");
    var reloadedScoreVideo=new ScorebugCatalog(scoreMotionPath);
    Check(reloadedScoreVideo.Layout.TouchdownVideo?.ChromaKeyColor=="#FF00B140"
        &&Math.Abs(reloadedScoreVideo.Layout.TouchdownVideo.ChromaKeyTolerance-0.21)<0.001
        &&reloadedScoreVideo.Layout.FieldGoalVideo?.ChromaKeyColor=="#FF2020FF",
        "score videos keep their file and chroma key across a save");
    var copiedScoreVideo=reloadedScoreVideo.Layout.Copy();
    Check(copiedScoreVideo.TouchdownVideo?.Path==touchdownVideo.Path
        &&copiedScoreVideo.FieldGoalVideo?.Path==fieldGoalVideo.Path,
        "a copied layout carries both score videos");
    reloadedScoreVideo.ApplyScoreVideoToLayout(true,null);
    Check(reloadedScoreVideo.Layout.TouchdownVideo is null&&reloadedScoreVideo.Layout.FieldGoalVideo is not null,
        "the touchdown and field-goal videos switch off independently");
    reloadedScoreVideo.ClearScoreCelebration(false);
    Check(reloadedScoreVideo.Layout.FieldGoalVideo is null,"a score celebration can be cleared completely");
    var plusSixVideo=new ScoreVideo{Path=@"C:\\clips\\plus-six.mp4",ChromaKeyColor="#FF00B140",ChromaKeyTolerance=0.14};
    var minusSixVideo=new ScoreVideo{Path=@"C:\\clips\\minus-six.mp4",ChromaKeyColor="#FF2020FF",ChromaKeyTolerance=0.08};
    reloadedScoreVideo.ApplyScoreVideoToLayout(6,plusSixVideo);
    reloadedScoreVideo.ApplyScoreVideoToLayout(-6,minusSixVideo);
    var valueRules=new ScorebugCatalog(scoreMotionPath);
    Check(valueRules.Layout.ScoreVideoForAmount(6)?.Path==plusSixVideo.Path
        &&valueRules.Layout.ScoreVideoForAmount(-6)?.Path==minusSixVideo.Path
        &&valueRules.Layout.ScoreVideoForAmount(3) is null,
        "score videos are selected by the exact signed score change");
    var minusSixTolerance=valueRules.Layout.ScoreVideoForAmount(-6)?.ChromaKeyTolerance??1;
    Check(valueRules.Layout.ScoreVideoForAmount(6)?.ChromaKeyColor=="#FF00B140"
        &&Math.Abs(minusSixTolerance-0.08)<0.001,
        "a value score video keeps its own chroma key in the saved layout");
    var copiedValueRules=valueRules.Layout.Copy();
    Check(copiedValueRules.ScoreVideoForAmount(6)?.Path==plusSixVideo.Path
        &&copiedValueRules.ScoreVideoForAmount(-6)?.Path==minusSixVideo.Path,
        "a copied layout carries every value score video");
    valueRules.ApplyScoreVideoToLayout(6,null);
    Check(valueRules.Layout.ScoreVideoForAmount(6) is null
        &&valueRules.Layout.ScoreVideoForAmount(-6)?.Path==minusSixVideo.Path,
        "one score value's video can be removed without clearing the others");
    var shimmerPreset=MotionClip.AnimationPreset("Shimmer");
    var colorCyclePreset=MotionClip.AnimationPreset("Color cycle");
    Check(shimmerPreset.Phases[0].Tracks.Count==0&&colorCyclePreset.Phases[0].Tracks.Count==0,
        "color-only animation presets do not inherit the default pop scale");
}
finally { if(File.Exists(scoreMotionPath))File.Delete(scoreMotionPath); }

var exportLayoutPath=Path.Combine(Path.GetTempPath(),$"layout-{Guid.NewGuid():N}.spl");
var displayPath=Path.Combine(Path.GetTempPath(),$"display-{Guid.NewGuid():N}.spd");
try
{
    var source=new ScorebugLayout{Name="Lower third"};
    source.Elements.Add(new ScorebugElement{Name="Widget",Kind=ScorebugElementKind.Html,Content="<b>Hi</b>",Rotation=12,BackgroundGradient=true,BackgroundColor2="#FF102030",TransitionSeconds=1.4,TransparentBackground=true});
    ScorebugFiles.SaveLayout(exportLayoutPath,source);
    var loadedLayout=ScorebugFiles.LoadLayout(exportLayoutPath)!;
    Check(loadedLayout.Name=="Lower third"&&loadedLayout.Elements.Single().BackgroundGradient&&loadedLayout.Elements.Single().Kind==ScorebugElementKind.Html&&loadedLayout.Elements[0].Content=="<b>Hi</b>"&&Math.Abs(loadedLayout.Elements[0].Rotation-12)<0.001,"a ScorePlus Layout file carries the artwork exactly");
    var freshLayout=ScorebugFiles.FreshCopy(loadedLayout);
    Check(freshLayout.Id!=loadedLayout.Id&&freshLayout.Elements[0].Id!=loadedLayout.Elements[0].Id,"an imported layout gets its own identity");

    var importPath=Path.Combine(Path.GetTempPath(),$"import-{Guid.NewGuid():N}.json");
    try
    {
        var importCatalog=new ScorebugCatalog(importPath);
        var before=importCatalog.ActiveDisplay.Layouts.Count;
        importCatalog.ImportLayout(loadedLayout);
        Check(importCatalog.ActiveDisplay.Layouts.Count==before+1&&importCatalog.ActiveDisplay.ActiveIndex==before,"an imported layout is added to the display and opened");
        importCatalog.ImportLayout(loadedLayout);
        Check(importCatalog.ActiveDisplay.Layouts.Select(l=>l.Id).Distinct().Count()==before+2,"importing the same layout twice leaves two independent layouts");
    }
    finally { if(File.Exists(importPath))File.Delete(importPath); }

    var display=new ScorebugDisplay{Name="Lower thirds"};
    display.Layouts.Add(source);
    display.Layouts.Add(new ScorebugLayout{Name="Ticker"});
    display.PublishedIndex=1;
    ScorebugFiles.SaveDisplay(displayPath,display);
    var loadedDisplay=ScorebugFiles.LoadDisplay(displayPath)!;
    Check(loadedDisplay.Name=="Lower thirds"&&loadedDisplay.Layouts.Count==2&&loadedDisplay.PublishedIndex==1,"a ScorePlus Display file carries every layout and its order");
    var freshDisplay=ScorebugFiles.FreshDisplay(loadedDisplay);
    Check(freshDisplay.Id!=loadedDisplay.Id&&freshDisplay.Layouts.All(l=>loadedDisplay.Layouts.All(o=>o.Id!=l.Id)),"an imported display gets fresh ids");

    var webGame=new GameEngine();webGame.NewGame("football");webGame.Score(true,7);
    var page=ScorebugHtml.Build(ScorebugLayout.Default(),webGame.State,"Broadcast");
    Check(page.Contains("data-token")&&page.Contains("ScorePlus")&&page.Contains("<html"),"the web export keeps the tokens a site can update");
    Check(page.Contains(">7<")||page.Contains("7"),"the web export prints the bound values onto the page");

    var arrowGame=new GameEngine();arrowGame.NewGame("football");arrowGame.SetPossession(true);
    var arrowLayout=new ScorebugLayout{Elements=[
        new ScorebugElement{Name="Home arrow",Content="",Icon=ScorebugIcon.PossessionArrow,Width=80,Height=40},
        new ScorebugElement{Name="Away arrow",Content="",Icon=ScorebugIcon.PossessionArrow,IconVisitors=true,Width=80,Height=40}]};
    var homeArrowPage=ScorebugHtml.Build(arrowLayout,arrowGame.State,"Possession");
    Check(homeArrowPage.Split("class=\"sp-arrow in").Length-1==2&&!homeArrowPage.Contains("class=\"sp-arrow out"),"the possession arrow sits on the side of the team with the ball");
    arrowGame.SetPossession(false);
    var awayArrowPage=ScorebugHtml.Build(arrowLayout,arrowGame.State,"Possession");
    Check(awayArrowPage.Split("class=\"sp-arrow out").Length-1==2&&!awayArrowPage.Contains(" flip\""),"switching possession moves the arrow without flipping it");
    arrowGame.SetPossession(true);
    arrowLayout.Elements[0].IconRotation=90;
    Check(ScorebugHtml.Build(arrowLayout,arrowGame.State,"Possession").Contains("rotate(90deg)"),"an icon is turned on its centre by the rotation property");
    var webBars=new ScorebugElement{Name="Timeouts",Content="",Icon=ScorebugIcon.TimeoutBars,Width=160,Height=60,IconBorderThickness=3,IconBorderColor="#FFE23B3B",IconGap=6};
    var webBarsPage=ScorebugHtml.Build(new ScorebugLayout{Elements=[webBars]},arrowGame.State,"Bars");
    Check(webBarsPage.Contains("sp-bar")&&webBarsPage.Contains("box-shadow:0 0 0 3px rgba(226,59,59,1)"),"the web export draws the icon border on each timeout bar");
    Check(webBarsPage.Contains("gap:6px"),"the web export uses the timeout bar gap in pixels");
    var freshItem=new ScorebugElement{Name="Fresh",Content="X"};
    Check(freshItem.TextAlign==ScorebugTextAlign.Center,"a new element centres its text");
    Check(Math.Abs(freshItem.TextShadowAngle-45)<0.001,"a new element's shadow falls down and to the right");
    var uncutLayout=new ScorebugLayout{Name="Fresh layout"};
    Check(uncutLayout.Transition==LayoutTransition.Cut&&uncutLayout.TransitionSeconds==0,"a new layout cuts instead of dissolving");
    var shadowItem=new ScorebugElement{Name="Shadowed",Content="TEXAS",TextShadow=true,TextShadowColor="#CC000000",TextShadowOffset=5,TextShadowSoftness=0};
    Check(ScorebugHtml.Build(new ScorebugLayout{Elements=[shadowItem]},arrowGame.State,"Shadow").Contains("text-shadow:"),"a text shadow is written into the web export");

    var reportRoster=Roster.Create("Home Roster");
    var bench=reportRoster.AddPlayer();bench.Name="Bench";bench.SetStat("Yards",0);
    var fullReport=GameReport.Build(webGame.State,[reportRoster]);
    Check(fullReport.Contains("Home Roster")&&fullReport.Contains("Bench"),"the game report lists every player, including a zero stat line");

    // ---------- per-piece hand-over keys and temporary pieces ----------
    var pieceClip=new MotionClip{Name="Piece test",Kind=MotionKind.Transition};
    var pieceEnter=new MotionPhase("Enter",0.5);
    pieceEnter.Tracks.Add(new MotionTrack(MotionTarget.X,(0,0),(0.5,120)){PieceId="element-a"});
    pieceEnter.Tracks.Add(new MotionTrack(MotionTarget.Opacity,(0,0),(0.5,1)));
    pieceClip.Phases.Add(pieceEnter);
    pieceClip.Pieces.Add(new MotionPiece{Name="Flash",Text="GO",Width=320,Height=120});
    pieceClip.Normalize();
    Check(pieceClip.Phase("Enter")!.Tracks.Count==2
        &&pieceClip.Phase("Enter")!.Tracks.Any(track=>track.PieceId=="element-a")
        &&pieceClip.Phase("Enter")!.Tracks.Any(track=>track.PieceId==""),"a transition keeps whole-graphic and per-piece tracks side by side");
    var pieceCopy=pieceClip.Snapshot();
    Check(pieceCopy.Pieces.Count==1&&pieceCopy.Pieces[0].Name=="Flash"
        &&pieceCopy.Phase("Enter")!.Tracks.Any(track=>track.PieceId=="element-a"),"a saved clip carries its temporary pieces and piece-scoped keys");

    // ---------- score-specific takes, temporary pieces and the layout timeline ----------
    var scoreGame=new GameEngine();scoreGame.NewGame("basketball");scoreGame.Score(true,3);
    Check(scoreGame.State.LastScoreAmount==3&&scoreGame.State.LastScoreHome
        &&ScoreboardTemplates.Bind("{{LAST_SCORE_CHANGE}} {{LAST_SCORE_ABBR}} {{LAST_SCORE_SIDE}}",scoreGame.State,null).StartsWith("+3 "),
        "the last score is kept and its score-change tokens are available to a timeline piece");
    Check(ScoreboardTemplates.Bind("{{LAST_SCORE_AMOUNT}}|{{LAST_SCORE_CHANGE}}",scoreGame.State,null)=="3|+3",
        "a temporary piece can print the actual score amount instead of a hard-coded number");
    var takeClip=new MotionClip{Name="Score takes",Kind=MotionKind.Animation,UseOnValueChange=true};
    var untriggeredTake=new MotionPhase("Value",0.4);
    untriggeredTake.Tracks.Add(new MotionTrack(MotionTarget.Scale,(0,1),(0.4,1.1)));
    var plus3=untriggeredTake.Copy();plus3.Name="Value +3";plus3.TriggerAmount=3;
    var plus6=untriggeredTake.Copy();plus6.Name="Value +6";plus6.TriggerAmount=6;
    takeClip.Phases.AddRange([untriggeredTake,plus3,plus6]);
    takeClip.Pieces.AddRange([
        new MotionPiece{Name="Three",Text="{{LAST_SCORE_CHANGE}}",TriggerAmount=3},
        new MotionPiece{Name="Six",Text="{{LAST_SCORE_CHANGE}}",TriggerAmount=6}
    ]);
    takeClip.Normalize();
    Check(ReferenceEquals(takeClip.ValuePhaseFor(3,true),plus3)&&ReferenceEquals(takeClip.ValuePhaseFor(6,true),plus6),
        "a value phase is chosen by the exact score that was pressed");
    Check(ReferenceEquals(takeClip.ValuePhaseFor(2,true),untriggeredTake),
        "a score with no take falls back to the untriggered phase");
    Check(takeClip.PiecesForTrigger(3,true).Select(piece=>piece.Name).SequenceEqual(["Three"])
        &&takeClip.PiecesForTrigger(6,true).Select(piece=>piece.Name).SequenceEqual(["Six"]),
        "a +3 temporary piece never appears for +6");
    scoreGame.Score(true,6);
    Check(takeClip.PiecesForTrigger(scoreGame.State.LastScoreAmount,scoreGame.State.LastScoreHome)
        .All(piece=>piece.Name!="Three"),"the live last-score amount filters the temporary pieces");
    var timelineClip=new MotionClip{Name="Timeline",Kind=MotionKind.Transition};
    timelineClip.PieceOrder=["first","second"];
    timelineClip.ItemStagger=0.12;
    timelineClip.Normalize();
    Check(timelineClip.PieceOrder.SequenceEqual(["first","second"])
        &&Math.Abs(timelineClip.ItemStagger-0.12)<0.001,
        "a layout timeline keeps its item order and gap when the clip is saved");

    // ---------- Daktronics All Sport 5000 RTD decoding ----------
    // Build one RTD packet exactly as the console does: SYN SOH header STX text EOT checksum ETX.
    static byte[] DaktronicsFrame(int offset,string text)
    {
        var body=new List<byte>{0x01};
        body.AddRange(System.Text.Encoding.ASCII.GetBytes("004210"+offset.ToString("D4")));
        body.Add(0x02);
        body.AddRange(System.Text.Encoding.ASCII.GetBytes(text));
        body.Add(0x04);
        var checksum=body.Aggregate(0,static (sum,value)=>(sum+value)&0xFF);
        var frame=new List<byte>{0x16};
        frame.AddRange(body);
        frame.AddRange(System.Text.Encoding.ASCII.GetBytes(checksum.ToString("X2")));
        frame.Add(0x17);
        return frame.ToArray();
    }

    var rtd=new DaktronicsRtdDecoder("football");
    DeviceSnapshot? rtdState=null;
    foreach(var (offset,text) in new[]{
        (1,"16:09"),(108,"  12"),(112,"   7"),(142," 2"),(122," 3"),(130," 1"),
        (201," 0:25.0z"),(220,"35"),(222,"1ST"),(225,"10")})
        rtdState=rtd.Feed(DaktronicsFrame(offset,text)) ?? rtdState;
    Check(rtdState?.ClockSeconds==969&&rtdState.HomeScore==12&&rtdState.AwayScore==7&&rtdState.Period==2,
        "Daktronics RTD packets splice clock, score and period fields into the persistent buffer");
    Check(rtdState.HomeTimeouts==3&&rtdState.AwayTimeouts==1&&rtdState.PlayClockSeconds==25,
        "Daktronics RTD decodes timeouts and the football play clock");
    Check(rtdState.Down==1&&rtdState.YardsToGo==10&&rtdState.BallOn==35,
        "Daktronics RTD decodes down, distance and ball spot");
    var hardwareGame=new GameEngine();hardwareGame.NewGame("football");hardwareGame.HardwareControlled=true;
    Check(hardwareGame.ApplyHardwareSnapshot(rtdState!),
        "a device snapshot changes the live game");
    Check(hardwareGame.State.HomeScore==12&&hardwareGame.State.AwayScore==7&&hardwareGame.State.ClockSeconds==969
        &&hardwareGame.State.Period==2&&hardwareGame.State.Down==1&&hardwareGame.State.YardsToGo==10,
        "hardware values reach the console without an operator undo point");
    var hardwareOutput=new GameEngine();hardwareOutput.LoadFromState(hardwareGame.CloneState());
    Check(hardwareOutput.UpdateLiveController(hardwareGame.State)==false,
        "a controller update is idempotent for the published copy");
    hardwareGame.SetFootballDistance(3,42);hardwareGame.SetPeriod(3);
    Check(hardwareOutput.UpdateLiveController(hardwareGame.State)
        &&hardwareOutput.State.YardsToGo==3&&hardwareOutput.State.YardsToGoal==42&&hardwareOutput.State.Period==3,
        "controller updates carry down, distance and period to the audience copy");
    hardwareGame.HardwareControlled=false;
    // Hardware owns the clock, score and period: a software Final must not survive a live frame.
    var hardwareAuthority=new GameEngine();hardwareAuthority.NewGame("football");hardwareAuthority.SetClockMessage(GameClockMessage.Final);hardwareAuthority.HardwareControlled=true;
    Check(hardwareAuthority.ApplyHardwareSnapshot(new DeviceSnapshot(ClockSeconds:123,ClockRunning:true,HomeScore:7))
        &&hardwareAuthority.State.ClockMessage==GameClockMessage.Clock
        &&hardwareAuthority.State.ClockSeconds==123&&hardwareAuthority.State.HomeScore==7,
        "a hardware frame overwrites the software clock message, clock and score");

    var basketballRtd=new DaktronicsRtdDecoder("basketball");
    DeviceSnapshot? basketballState=null;
    foreach(var (offset,text) in new[]{
        (1," 0:44"),(108,"  21"),(112,"  19"),(201," 0:18.4z"),(236," 4"),(238," 2")})
        basketballState=basketballRtd.Feed(DaktronicsFrame(offset,text)) ?? basketballState;
    Check(basketballState?.ShotClockSeconds==18&&basketballState.HomeFouls==4&&basketballState.AwayFouls==2,
        "Daktronics RTD uses the basketball shot-clock and foul fields");

    // ---------- every clock button reaches the software ----------
    // RTD sends clock values but no running flag, so each clock is judged from its own readings:
    // a value that decreases is running, one that holds still was stopped.
    var runTrack=new ClockRunTracker(1000);
    Check(runTrack.Track(600,0)==null,"one clock reading does not guess whether the clock runs");
    Check(runTrack.Track(599,500)==true&&runTrack.Track(598,1000)==true,"a decreasing clock is running");
    Check(runTrack.Track(598,2600)==false,"a clock that holds still is stopped");
    Check(runTrack.Track(540,2700)==true&&runTrack.Track(540,3800)==false,
        "a clock set back reads as running until it holds still again");
    runTrack.Reset();
    Check(runTrack.Track(24,4000)==null,"a tracker that was reset forgets the previous game");
    var shotTrack=new ClockRunTracker(1000);
    // The shot and play clocks move independently of the game clock.
    shotTrack.Track(24,0);shotTrack.Track(23,500);
    var playTrack=new ClockRunTracker(1000);
    playTrack.Track(25,0);playTrack.Track(25,3000);
    Check(shotTrack.Track(22,1000)==true&&playTrack.Track(25,3500)==false,
        "the shot clock and the play clock are tracked separately");

    // ---------- b1.0: clock shapes, team records and a sport switch that keeps the teams ----------
    Check(GameEngine.FormatClock(600,ClockStyle.Padded)=="10:00"
        &&GameEngine.FormatClock(599,ClockStyle.Padded)=="09:59"
        &&GameEngine.FormatClock(59,ClockStyle.Padded)=="0:59",
        "the padded clock prints 10:00, 09:59 and 0:59");
    Check(GameEngine.FormatClock(600,ClockStyle.Compact)=="10:00"
        &&GameEngine.FormatClock(599,ClockStyle.Compact)=="9:59"
        &&GameEngine.FormatClock(59,ClockStyle.Compact)==":59",
        "the compact clock drops the leading zero and prints :59 under a minute");
    var identityGame=new GameEngine();identityGame.NewGame("football");
    identityGame.SetTeamIdentity(true,"Eagles","EAG",null,"#FF112233","#FF445566","Birds","8-2");
    Check(ScoreboardTemplates.Bind("{{HOME_RECORD}}",identityGame.State)=="8-2",
        "a team record is saved in team details and prints through its binding");
    identityGame.NewGame("soccer",keepTeamIdentity:true);
    Check(identityGame.State.HomeTeam=="Eagles"&&identityGame.State.HomeRecord=="8-2"&&identityGame.State.SportId=="soccer",
        "switching sport keeps the teams and their records");
    var identityReloaded=new GameEngine();identityReloaded.LoadFromState(identityGame.State);
    Check(identityReloaded.State.HomeRecord=="8-2","a team record survives a state reload");

    // ---------- b1.0: automatic results and quick buttons in the game save ----------
    Check(GameEngine.ApplyResult("4-0",1)=="5-0"&&GameEngine.ApplyResult("4-0",-1)=="4-1",
        "a win or loss adds to a two-part record without inventing a tie column");
    Check(GameEngine.ApplyResult("4-0",0)=="4-0-1"&&GameEngine.ApplyResult("5-7-1",1)=="6-7-1",
        "a tie becomes win-loss-tie and an existing tie column is kept");
    Check(GameEngine.ApplyResult("",1)==""&&GameEngine.ApplyResult("not a record",1)=="not a record",
        "an empty or malformed record is never changed by a result");
    var autoRecord=new GameEngine();autoRecord.NewGame("basketball");
    autoRecord.State.Period=autoRecord.State.TotalPeriods;autoRecord.State.ClockSeconds=1;
    autoRecord.State.HomeRecord="4-0";autoRecord.State.AwayRecord="5-7-1";autoRecord.Score(true,2);
    GameEngine.AutoUpdateRecordEnabled=true;autoRecord.State.ClockRunning=true;Thread.Sleep(1100);autoRecord.Tick();
    GameEngine.AutoUpdateRecordEnabled=false;
    Check(autoRecord.State.HomeRecord=="5-0"&&autoRecord.State.AwayRecord=="5-8-1"
        &&autoRecord.State.GameEnded&&autoRecord.State.RecordSettled,
        "the final whistle marks the game final and adds a win and a loss to both team records");
    // A tied regulation game is held at End of Reg. while overtime is still possible. The record
    // is only settled when a winner emerges, unless the operator chooses a tie period.
    var tieGame=new GameEngine();tieGame.NewGame("football");
    tieGame.State.HomeRecord="5-2";tieGame.State.AwayRecord="5-2";
    tieGame.State.Period=tieGame.State.TotalPeriods;tieGame.State.ClockSeconds=1;
    tieGame.Score(true,7);tieGame.Score(false,7);
    GameEngine.AutoUpdateRecordEnabled=true;GameEngine.TieAllowedAtPeriod=0;
    tieGame.State.ClockRunning=true;Thread.Sleep(1100);tieGame.Tick();
    Check(tieGame.State.ClockMessage==GameClockMessage.EndOfRegulation&&!tieGame.State.GameEnded
        &&!tieGame.State.RecordSettled&&tieGame.State.HomeRecord=="5-2",
        "a tied regulation game waits at End of Reg. instead of recording a tie");
    tieGame.State.Period=5;tieGame.State.ClockSeconds=1;tieGame.State.ClockRunning=true;
    Thread.Sleep(1100);tieGame.Tick();
    Check(tieGame.State.ClockMessage==GameClockMessage.EndOfRegulation&&!tieGame.State.RecordSettled,
        "a tie after overtime also stays open until a winner is found");
    tieGame.Score(true,3);tieGame.EndGame();
    Check(tieGame.State.GameEnded&&tieGame.State.RecordSettled&&tieGame.State.HomeRecord=="6-2"
        &&tieGame.State.AwayRecord=="5-3",
        "a winner in overtime settles both records");
    var tieEnd=new GameEngine();tieEnd.NewGame("football");
    tieEnd.State.HomeRecord="5-2";tieEnd.State.AwayRecord="5-2";
    tieEnd.State.Period=tieEnd.State.TotalPeriods;tieEnd.Score(true,7);tieEnd.Score(false,7);
    GameEngine.AutoUpdateRecordEnabled=true;GameEngine.TieAllowedAtPeriod=0;
    Check(tieEnd.EndGame()&&tieEnd.State.GameEnded&&tieEnd.State.RecordSettled
        &&tieEnd.State.ClockMessage==GameClockMessage.Final
        &&tieEnd.State.HomeRecord=="5-2-1"&&tieEnd.State.AwayRecord=="5-2-1",
        "End Game records a tie instead of leaving the records unchanged");
    var tieAtFour=new GameEngine();tieAtFour.NewGame("football");
    tieAtFour.State.HomeRecord="5-2";tieAtFour.State.AwayRecord="5-2";
    tieAtFour.State.Period=tieAtFour.State.TotalPeriods;tieAtFour.State.ClockSeconds=1;
    tieAtFour.Score(true,7);tieAtFour.Score(false,7);
    GameEngine.TieAllowedAtPeriod=4;tieAtFour.State.ClockRunning=true;Thread.Sleep(1100);tieAtFour.Tick();
    Check(tieAtFour.State.GameEnded&&tieAtFour.State.RecordSettled
        &&tieAtFour.State.HomeRecord=="5-2-1"&&tieAtFour.State.AwayRecord=="5-2-1",
        "choosing regulation as the tie period records a 5-2-1 tie");
    GameEngine.AutoUpdateRecordEnabled=false;GameEngine.TieAllowedAtPeriod=0;
    var endedGame=new GameEngine();endedGame.NewGame("baseball");
    endedGame.State.HomeRecord="4-0";endedGame.State.AwayRecord="";endedGame.Score(true,1);
    Check(endedGame.EndGame()&&endedGame.State.GameEnded&&endedGame.State.RecordSettled
        &&endedGame.State.HomeRecord=="5-0"&&endedGame.State.AwayRecord=="",
        "End Game stops the game and records the result even when automatic updates are off");
    Check(!endedGame.EndGame()&&endedGame.State.HomeRecord=="5-0",
        "an already ended game is not counted twice");
    Check(endedGame.Undo()&&!endedGame.State.GameEnded&&!endedGame.State.RecordSettled
        &&endedGame.State.HomeRecord=="4-0",
        "End Game and its record update can be undone");
    var pendingFinal=new GameEngine();pendingFinal.NewGame("football");
    pendingFinal.State.HomeRecord="5-2";pendingFinal.State.AwayRecord="5-2";
    pendingFinal.Score(true,7);pendingFinal.Score(false,7);
    pendingFinal.State.GameEnded=true;pendingFinal.State.ClockMessage=GameClockMessage.Final;
    GameEngine.AutoUpdateRecordEnabled=false;
    Check(pendingFinal.EndGame()&&pendingFinal.State.RecordSettled
        &&pendingFinal.State.HomeRecord=="5-2-1"&&pendingFinal.State.AwayRecord=="5-2-1",
        "End Game still records a tie when the clock already marked the game final");
    var restartGame=new GameEngine();restartGame.NewGame("football");
    restartGame.SetTeamIdentity(true,"Restart Home","RST",null,"#FF112233","#FF445566",mascot:"Eagles",record:"2-0",ranking:"#7",divisionRecord:"1-0");
    restartGame.State.HomeRosterId="roster-1";
    restartGame.Score(true,7);restartGame.Score(false,3);
    restartGame.State.HomeTimeouts=1;restartGame.State.Period=3;restartGame.State.ClockSeconds=87;
    restartGame.EndGame();
    var settledRecord=restartGame.State.HomeRecord;
    Check(restartGame.RestartGame()&&!restartGame.State.GameEnded&&!restartGame.State.RecordSettled
        &&settledRecord=="3-0"
        &&restartGame.State.HomeScore==0&&restartGame.State.AwayScore==0
        &&restartGame.State.Period==1&&restartGame.State.ClockSeconds==restartGame.State.PeriodSeconds
        &&restartGame.State.HomeTimeouts==restartGame.State.HomeTimeoutLimit,
        "Restart Game clears the final, score and clocks");
    Check(restartGame.State.HomeTeam=="Restart Home"&&restartGame.State.HomeAbbreviation=="RST"
        &&restartGame.State.HomePrimaryColor=="#FF112233"&&restartGame.State.HomeMascot=="Eagles"
        &&restartGame.State.HomeRanking=="#7"&&restartGame.State.HomeDivisionRecord=="1-0"
        &&restartGame.State.HomeRecord==settledRecord&&restartGame.State.HomeRosterId=="roster-1",
        "Restart Game keeps the team properties and the settled record");
    Check(!restartGame.RestartGame(),"a running game is not restarted by the End Game button");
    var quickSave=Path.Combine(Path.GetTempPath(),$"quick-buttons-{Guid.NewGuid():N}.spg");
    engine.NewGame("basketball");
    engine.State.QuickLayouts=[new SavedQuickLayout{Label="Flag Layout",DisplayId="main",LayoutId="flag"}];
    engine.State.QuickMedia=[new SavedQuickMedia{Label="Replay",Path="C:\\clips\\replay.mp4"}];
    engine.State.QuickButtonsSaved=true;engine.Save(quickSave);
    var quickReload=new GameEngine();quickReload.Load(quickSave);
    Check(quickReload.State.QuickButtonsSaved&&quickReload.State.QuickLayouts.Single().Label=="Flag Layout"
        &&quickReload.State.QuickMedia.Single().Path=="C:\\clips\\replay.mp4",
        "quick layout and media buttons travel inside the game save");
    File.Delete(quickSave);

    // ---------- league cloud snapshot, feed parsing and ticker ----------
    var cloudGame=new GameEngine();cloudGame.NewGame("football");
    cloudGame.SetTeams("Cloud Home","Cloud Away");cloudGame.State.GameName="Friday Night";
    cloudGame.Score(true,14);cloudGame.Score(false,7);
    var cloudUpload=LeagueCloudUpload.From(cloudGame.State,"fall-league");
    Check(cloudUpload.League=="fall-league"&&cloudUpload.GameId==cloudGame.State.GameId
        &&cloudUpload.HomeScore==14&&cloudUpload.Status=="live"&&cloudUpload.HomeTeam=="Cloud Home",
        "the league upload carries the stable game id, teams, score and live status");
    cloudGame.State.ClockMessage=GameClockMessage.EndOfRegulation;
    Check(LeagueCloudUpload.From(cloudGame.State,"fall-league").Status=="end_of_reg",
        "the league upload marks a held tie as End of Reg.");
    var feedGames=new[]
    {
        new LeagueGame{AwayTeam="Bears",HomeTeam="Eagles",AwayScore=2,HomeScore=4,PeriodLabel="Q4",Clock="1:20",Status="live"},
        new LeagueGame{AwayTeam="Tigers",HomeTeam="Hawks",HomeScore=3,PeriodLabel="FINAL",Status="final"}
    };
    var feedJson=JsonSerializer.Serialize(feedGames);
    var parsedGames=LeagueCloudClient.Parse(feedJson);
    var wrappedGames=LeagueCloudClient.Parse($"{{\"games\":{feedJson}}}");
    Check(parsedGames.Count==2&&wrappedGames.Count==2&&parsedGames[0].TickerLine.Contains("Bears 2")
        &&parsedGames[1].StateLine.Contains("FINAL"),
        "the league feed accepts a bare array or a games wrapper and exposes ticker text");
    Check(LeagueTicker.Format(parsedGames).Contains("Eagles 4")&&LeagueTicker.Format([]).Contains("waiting for cloud feed"),
        "the league ticker joins received games and prints a waiting state for an empty feed");

    // ---------- node rules and hand-over chroma keying ----------
    var automationPath=Path.Combine(Path.GetTempPath(),$"automation-{Guid.NewGuid():N}.json");
    var chromaPath=Path.Combine(Path.GetTempPath(),$"transition-chroma-{Guid.NewGuid():N}.json");
    try
    {
        var automationCatalog=new ScorebugCatalog(automationPath);
        var automationDisplay=automationCatalog.ActiveDisplay;
        var target=automationCatalog.Layout.Elements.First(element=>element.Name=="Home team");
        var rule=new AutomationRule{Name="Play clock warning",LayoutId=automationDisplay.Layouts[0].Id,AtTime="7:05",AtTimeDaily=true};
        rule.Conditions.Add(new AutomationCondition{Field=AutomationField.PlayClock,Operator=AutomationOperator.Less,Value=5});
        rule.Actions.Add(new AutomationAction{Kind=AutomationActionKind.SetTextColor,LayoutId=automationDisplay.Layouts[0].Id,ElementId=target.Id,Value="#FFFF3B30",ColorSource=ScorebugColorSource.HomePrimary});
        automationCatalog.UpdateAutomations(automationDisplay.Id,[rule]);
        var automationReloaded=new ScorebugCatalog(automationPath);
        var savedRule=automationReloaded.ActiveDisplay.Automations.Single();
        Check(savedRule.Name=="Play clock warning"&&savedRule.LayoutId==automationDisplay.Layouts[0].Id
            &&savedRule.Conditions.Single().Field==AutomationField.PlayClock
            &&savedRule.Actions.Single().Kind==AutomationActionKind.SetTextColor&&savedRule.Actions.Single().Value=="#FFFF3B30"
            &&savedRule.Actions.Single().ColorSource==ScorebugColorSource.HomePrimary
            &&savedRule.AtTime=="07:05"&&savedRule.AtTimeDaily,
            "conditionals, their layout scope, actions, team-palette colors and real-world time trigger persist with their display");
        Check(AutomationRules.NormalizeTime("19:30")=="19:30"&&AutomationRules.NormalizeTime("25:00")==""
            &&AutomationRules.NormalizeTime("7:5:3")=="07:05:03"&&AutomationRules.NormalizeTime("19:30:75")=="",
            "a real-world time trigger accepts HH:mm or HH:mm:ss and rejects an impossible time");
        var atSecond=new DateTime(2026,11,20,19,30,45);
        Check(AutomationRules.TimeMatches("19:30:45",atSecond)&&!AutomationRules.TimeMatches("19:30:44",atSecond)
            &&AutomationRules.TimeMatches("19:30",atSecond),
            "an HH:mm:ss trigger matches its exact second while an HH:mm trigger covers the minute");
        var clockParsed=AutomationRules.TryParseClockValue("00:59",out var clockSeconds)
            &&AutomationRules.TryParseClockValue("1:30",out var ninetySeconds)&&ninetySeconds==90
            &&!AutomationRules.TryParseClockValue("00:75",out _);
        Check(clockParsed&&clockSeconds==59&&AutomationRules.FormatClockValue(59)=="00:59"
            &&AutomationRules.FormatClockValue(600)=="10:00"&&AutomationRules.IsClockField(AutomationField.GameClock)
            &&!AutomationRules.IsClockField(AutomationField.HomeScore),
            "clock conditions are typed and shown as MM:SS while still comparing seconds");
        Check(AutomationRules.HasClockToken("{{GAME_CLOCK}}")&&AutomationRules.HasClockToken("{{PLAY_CLOCK}}")
            &&!AutomationRules.HasClockToken("{{HOME_SCORE}}"),
            "only timing-clock elements qualify for a decimal column");
        Check(AutomationRules.ValueChoices(AutomationField.PossessionSide).SequenceEqual(["Home","Away"]),
            "possession offers Home and Away as a value list instead of free text");
        var paletteState=new GameState{HomePrimaryColor="#FF123456",AwaySecondaryColor="#FF654321"};
        Check(AutomationRules.ResolveColor(savedRule.Actions.Single(),paletteState)=="#FF123456",
            "a conditional color can resolve against the home team's primary color");
        Check(new AutomationCondition{Field=AutomationField.PossessionSide,Operator=AutomationOperator.Equal,Text="Away"}.Matches(new GameState{HomePossession=false}),
            "possession is available as a readable Home/Away condition");
        var ruleEngine=new GameEngine();ruleEngine.NewGame("football");ruleEngine.SetPlayClock(3);
        Check(savedRule.Matches(ruleEngine.State),"a play-clock condition matches while the clock is below its threshold");
        ruleEngine.SetPlayClock(8);
        Check(!savedRule.Matches(ruleEngine.State),"a play-clock condition stops matching above its threshold");

        // Rule bundles carry more than one rule, and the expanded graph can see flags, timeouts,
        // cards and team figures without making one element per value.
        var secondRule=new AutomationRule{Name="Flag and yards",BypassOutputUpdate=true};
        secondRule.Conditions.Add(new AutomationCondition{Field=AutomationField.PenaltyActive,Operator=AutomationOperator.IsTrue});
        secondRule.Conditions.Add(new AutomationCondition{Field=AutomationField.PenaltyType,Operator=AutomationOperator.Equal,Text="Holding"});
        secondRule.Conditions.Add(new AutomationCondition{Field=AutomationField.HomeYards,Operator=AutomationOperator.Greater,Value=300});
        secondRule.Conditions.Add(new AutomationCondition{Field=AutomationField.HomeTimeouts,Operator=AutomationOperator.Equal,Value=1});
        var ruleBundle=Path.Combine(Path.GetTempPath(),$"rules-{Guid.NewGuid():N}.spr");
        try
        {
            RuleFiles.Save(ruleBundle,new AutomationRule?[]{rule,secondRule});
            var importedRules=RuleFiles.Load(ruleBundle);
            Check(importedRules?.Count==2&&importedRules[1].Conditions.Count==4
                &&importedRules[1].Conditions[1].Field==AutomationField.PenaltyType
                &&importedRules[1].BypassOutputUpdate,
                "a ScorePlus Rule .spr bundle exports and imports multiple rules at once, including the live-bypass choice");
            var flagState=new GameState{PenaltyActive=true,PenaltyType="Holding",HomeYards=347,HomeTimeouts=1,
                HomeYellowCards=2,AwayRedCards=1,BallOnHomeSide=false,HomeTimeoutLimit=3,TimeoutClockSeconds=42};
            Check(secondRule.Matches(flagState),"flag, flag type, yards and timeouts all evaluate from the game state");
            flagState.PenaltyType="Offside";
            Check(!secondRule.Matches(flagState),"the flag-type condition rejects another penalty");
            Check(new AutomationCondition{Field=AutomationField.HomeYellowCards,Operator=AutomationOperator.GreaterOrEqual,Value=2}.Matches(flagState),
                "a card condition reads the home team's yellow cards");
            Check(new AutomationCondition{Field=AutomationField.HomeTimeoutLimit,Operator=AutomationOperator.Equal,Value=3}.Matches(flagState),
                "the timeout limit is available as a rule condition");
            var numericLabels=AutomationRules.OperatorsFor(AutomationField.PlayClock).Select(option=>option.Label).ToArray();
            Check(new[]{"Is Greater Than","Is Less Than","Is Less Than or Equal To","Is Greater Than or Equal To","Is Equal"}
                    .All(label=>numericLabels.Contains(label)),
                "numeric conditions offer the requested comparisons");
            var waitRule=new AutomationRule{Name="Flag layout and back"};
            waitRule.Conditions.Add(new AutomationCondition{Field=AutomationField.PenaltyActive,Operator=AutomationOperator.IsTrue});
            waitRule.Conditions.Add(new AutomationCondition{Field=AutomationField.PenaltyActive,Operator=AutomationOperator.IsFalse,WaitUntil=true});
            waitRule.Actions.Add(new AutomationAction{Kind=AutomationActionKind.SwitchLayout,LayoutId=automationDisplay.Layouts[0].Id,Phase=AutomationActionPhase.OnMatch});
            waitRule.Actions.Add(new AutomationAction{Kind=AutomationActionKind.SwitchLayout,LayoutId=automationDisplay.Layouts[0].Id,Phase=AutomationActionPhase.AfterWait});
            waitRule.Actions.Add(new AutomationAction{Kind=AutomationActionKind.SetText,ElementId=target.Id,Value="NO FLAG",Phase=AutomationActionPhase.Else});
            RuleFiles.Save(ruleBundle,new AutomationRule?[]{waitRule});
            var waitImport=RuleFiles.Load(ruleBundle)?.SingleOrDefault();
            Check(waitImport is not null&&waitImport.Conditions.Count==2&&waitImport.Conditions[1].WaitUntil
                &&waitImport.Actions[1].Phase==AutomationActionPhase.AfterWait
                &&waitImport.Actions[2].Phase==AutomationActionPhase.Else,
                "wait-until conditions and action phases travel in a ScorePlus Rule bundle");
            var waitState=new GameState{PenaltyActive=true};
            Check(waitImport!.Matches(waitState)&&!waitImport.MatchesWait(waitState),
                "a flag-down trigger matches while its wait-until condition does not");
            waitState.PenaltyActive=false;
            Check(!waitImport.Matches(waitState)&&waitImport.MatchesWait(waitState),
                "the wait-until condition becomes true when the flag goes away");
        }
        finally { if(File.Exists(ruleBundle)) File.Delete(ruleBundle); }

        var chromaCatalog=new ScorebugCatalog(chromaPath);
        chromaCatalog.Update(layout=>{layout.TransitionVideoPath=@"C:\\clips\\transition.mp4";layout.TransitionVideoChromaKeyColor="#FF00B140";layout.TransitionVideoChromaKeyTolerance=0.23;layout.TransitionVideoCutSeconds=2.4;});
        var chromaReloaded=new ScorebugCatalog(chromaPath);
        Check(chromaReloaded.Layout.TransitionVideoChromaKeyColor=="#FF00B140"&&Math.Abs(chromaReloaded.Layout.TransitionVideoChromaKeyTolerance-0.23)<0.001,
            "a layout hand-over video keeps its chroma key color and tolerance across a save");
        Check(Math.Abs(chromaReloaded.Layout.TransitionVideoCutSeconds-2.4)<0.001,
            "a layout hand-over video keeps the beat when the incoming layout cuts in");
        chromaReloaded.Update(layout=>layout.TransitionVideoCutSeconds=90);
        Check(new ScorebugCatalog(chromaPath).Layout.TransitionVideoCutSeconds<=30,
            "a hand-over cut beat is clamped to a safe range");
    }
    finally
    {
        if(File.Exists(automationPath))File.Delete(automationPath);
        if(File.Exists(chromaPath))File.Delete(chromaPath);
    }

    // Made icons can carry a different design for each game value, with its own color, position,
    // size, rotation and opacity. These are the values the studio and exported HTML both read.
    var iconStatePath=Path.Combine(Path.GetTempPath(),$"icons-{Guid.NewGuid():N}.json");
    try
    {
        CustomIconStore.UsePath(iconStatePath);
        var made=new CustomIcon{Name="Possession mark",Glyph="●",Color="#FFFFFFFF",Plate="#00000000"};
        made.States.Add(new CustomIconState
        {
            Condition=new AutomationCondition{Field=AutomationField.PossessionSide,Operator=AutomationOperator.Equal,Text="Away"},
            Glyph="A",ImagePath=@"C:\art\away.png",Color="#FF112233",Plate="#FF445566",Round=false,Anchor=CustomIconAnchor.Left,OffsetX=8,OffsetY=-4,Scale=1.4,Opacity=0.6,Rotation=20
        });
        made.States.Add(new CustomIconState
        {
            Condition=new AutomationCondition{Field=AutomationField.PossessionSide,Operator=AutomationOperator.Equal,Text="Home"},
            Glyph="H",Color="#FF778899",OffsetX=-6,Scale=0.8
        });
        var stored=CustomIconStore.Save(made.Copy());
        var away=stored.Resolve(new GameState{HomePossession=false});
        var home=stored.Resolve(new GameState{HomePossession=true});
        Check(stored.States.Count==2&&away.Glyph=="A"&&home.Glyph=="H"
            &&away.Color=="#FF112233"&&away.Anchor==CustomIconAnchor.Left&&away.OffsetX==8&&Math.Abs(away.Scale-1.4)<0.001&&Math.Abs(away.Opacity-0.6)<0.001
            &&away.ImagePath==@"C:\art\away.png"&&home.ImagePath=="",
            "a made icon chooses the first matching data state, including its image, color, location, scale and opacity");
        Check(home.Color=="#FF778899"&&home.Round,"each icon state keeps its own plate and roundness");
        var fallback=new CustomIcon{Glyph="F",Color="#FFFFFFFF"};
        fallback.States.Add(new CustomIconState{Condition=new AutomationCondition{Field=AutomationField.PossessionSide,Operator=AutomationOperator.Equal,Text="Neither"},Glyph="X"});
        Check(fallback.Resolve(new GameState{HomePossession=false}).Glyph=="F","the fallback icon design draws when no data state matches");
        var copied=stored.Copy();
        Check(!ReferenceEquals(copied.States[0],stored.States[0])&&copied.States[0].Glyph=="A","copying an icon deep-copies its data states");
        var reloadedIcon=CustomIconStore.Find(stored.Id);
        Check(reloadedIcon is not null&&reloadedIcon.States.Count==2&&reloadedIcon.Resolve(new GameState{HomePossession=true}).Glyph=="H",
            "icon data states survive a save and reload");
        // A made icon's motion is part of its look, so it survives the library and its resolved states.
        made.Animation=CustomIconAnimation.Pulse;
        var animated=CustomIconStore.Save(made.Copy());
        Check(animated.Animation==CustomIconAnimation.Pulse&&CustomIconStore.Find(animated.Id)?.Animation==CustomIconAnimation.Pulse
            &&animated.Resolve(new GameState{HomePossession=false}).Animation==CustomIconAnimation.Pulse,
            "a made icon keeps its animation through the library and its resolved look");
        // A ScorePlus Icon file carries one icon and its data states between machines, and imports
        // as a new library entry rather than reusing the file's ids.
        var iconFile=Path.Combine(Path.GetTempPath(),$"icon-{Guid.NewGuid():N}.spi");
        try
        {
            var shared=new CustomIcon{Name="Shared icon",Glyph="◆",Color="#FF102030",Plate="#FF405060",Round=false,OffsetX=3,Scale=1.2,Opacity=0.8,Rotation=15};
            shared.States.Add(new CustomIconState{Condition=new AutomationCondition{Field=AutomationField.PossessionSide,Operator=AutomationOperator.Equal,Text="Home"},Glyph="H",ImagePath=@"C:\art\home.png",Color="#FF00FF00",Anchor=CustomIconAnchor.Right,OffsetY=-2});
            IconFiles.Save(iconFile,shared);
            var imported=IconFiles.Load(iconFile);
            Check(imported is not null&&imported.Name=="Shared icon"&&imported.Glyph=="◆"
                &&imported.States.Count==1&&imported.States[0].Glyph=="H"&&imported.States[0].ImagePath==@"C:\art\home.png"&&imported.States[0].Condition.Text=="Home"
                &&imported.States[0].Anchor==CustomIconAnchor.Right
                &&imported.Id!=shared.Id&&imported.States[0].Id!=shared.States[0].Id,
                "a .spi file carries an icon and its data states and imports as an independent copy");
            File.WriteAllText(iconFile,"not a ScorePlus icon");
            Check(IconFiles.Load(iconFile) is null,"a damaged .spi file is refused");
        }
        finally { if(File.Exists(iconFile))File.Delete(iconFile); }
    }
    finally
    {
        CustomIconStore.UsePath(null);
        if(File.Exists(iconStatePath))File.Delete(iconStatePath);
    }
}
finally
{
    if(File.Exists(exportLayoutPath))File.Delete(exportLayoutPath);
    if(File.Exists(displayPath))File.Delete(displayPath);
}

// A decimal column moves many times a second, and it does so on its own event: the show's general
// change event stays at whole seconds so nothing else is rebuilt at that rate.
{
    var fractionEngine=new GameEngine();
    fractionEngine.NewGame("football");
    fractionEngine.SetClock(600);
    var whole=0;var fractions=0;
    fractionEngine.Changed+=()=>whole++;
    fractionEngine.FractionsChanged+=()=>fractions++;
    fractionEngine.ToggleClock();
    var until=DateTime.UtcNow.AddMilliseconds(320);
    while(DateTime.UtcNow<until){fractionEngine.Tick();Thread.Sleep(10);}
    Check(fractions==0,"a show without decimals never wakes for a fraction");
    fractionEngine.ClockDecimalsInUse=true;
    whole=0;fractions=0;
    until=DateTime.UtcNow.AddMilliseconds(320);
    while(DateTime.UtcNow<until){fractionEngine.Tick();Thread.Sleep(10);}
    Check(fractions>=6,"a decimal column reports every tick, not ten times a second");
    Check(whole<=1,"a running clock does not report whole-second changes ten times a second");
    var printed=GameEngine.FormatClock(fractionEngine.State.ClockSeconds,ClockStyle.Padded,2,fractionEngine.State.ClockFraction,countDown:true);
    Check(printed.Contains('.')&&printed.Length>=6,"a two-decimal clock prints its hundredths: "+printed);
    Check(GameEngine.FormatClock(59,ClockStyle.Padded,1,0.8,countDown:true)=="0:59.8"
        &&GameEngine.FormatClock(59,ClockStyle.Padded,1,0.0,countDown:true)=="0:59.0"
        &&GameEngine.FormatClock(58,ClockStyle.Padded,1,1.0,countDown:true)=="0:58.9",
        "switching decimals on at 59 keeps the whole second at 59 instead of dropping to 58");
}

// Undo steps the show back one action, and Redo puts it on air again.
{
    var history=new GameEngine();
    history.NewGame("football");
    Check(!history.CanUndo&&!history.CanRedo,"a new game has nothing to undo or redo");
    history.Score(true,3);
    Check(history.State.HomeScore==3&&history.CanUndo,"scoring records an undo step");
    Check(history.Undo()&&history.State.HomeScore==0,"undo takes the score back");
    Check(history.CanRedo,"undo leaves a redo step");
    Check(history.Redo()&&history.State.HomeScore==3,"redo puts the score back");
    history.Score(false,2);
    Check(!history.CanRedo,"a new action clears the redo branch");
}

// Every conditionals page saves with the show: a layout's own rules, the media rules and the macro
// rules all come back on their own pages after a reload.
{
    var scopePath=Path.Combine(Path.GetTempPath(),$"cond-scopes-{Guid.NewGuid():N}.json");
    try
    {
        var catalog=new ScorebugCatalog(scopePath);
        var display=catalog.ActiveDisplay;
        var layoutId=catalog.Layout.Id;
        AutomationCondition Less()=>new(){Field=AutomationField.PlayClock,Operator=AutomationOperator.Less,Value=5};
        catalog.UpdateAutomations(display.Id,
        [
            new AutomationRule{Name="Layout rule",Scope=AutomationScope.Layout,LayoutId=layoutId,Conditions=[Less()],Actions=[new AutomationAction{Kind=AutomationActionKind.SetTextColor,LayoutId=layoutId,ElementId="x",Value="#FFFF3B30"}]},
            new AutomationRule{Name="Media rule",Scope=AutomationScope.Media,Conditions=[Less()],Actions=[new AutomationAction{Kind=AutomationActionKind.MediaOnAir,Value="clip.mp4"}]},
            new AutomationRule{Name="Macro rule",Scope=AutomationScope.Macro,Conditions=[Less()],Actions=[new AutomationAction{Kind=AutomationActionKind.RunMacro,Value="macro-1"}]}
        ]);
        var reloaded=new ScorebugCatalog(scopePath);
        var rules=reloaded.FindDisplay(display.Id)!.Automations;
        Check(rules.Count==3,"every conditionals page is saved with the show");
        Check(rules.Any(rule=>rule.Scope==AutomationScope.Media&&rule.Actions[0].Value=="clip.mp4")
            &&rules.Any(rule=>rule.Scope==AutomationScope.Macro&&rule.Actions[0].Value=="macro-1")
            &&rules.Any(rule=>rule.Scope==AutomationScope.Layout&&rule.LayoutId==layoutId),
            "each rule reloads onto its own page and keeps its layout");
    }
    finally{ if(File.Exists(scopePath))File.Delete(scopePath); }
}

// Ending a game only stops the clocks and marks the result final, so undoing it must put the
// clock, the period, the down and the distance back exactly as they were.
{
    var endEngine=new GameEngine();
    endEngine.NewGame("football");
    endEngine.SetClock(345);
    endEngine.SetDown(2);
    endEngine.State.YardsToGo=7;
    endEngine.State.YardsToGoal=35;
    endEngine.State.Period=3;
    endEngine.State.ClockRunning=true;
    var seconds=endEngine.State.ClockSeconds;
    Check(endEngine.EndGame(),"a game can be ended from the console");
    Check(!endEngine.State.ClockRunning&&endEngine.State.GameEnded,"ending a game stops the clocks and marks it final");
    Check(endEngine.Undo(),"the end of a game can be undone");
    Check(endEngine.State.ClockSeconds==seconds,"undoing the end restores the game clock");
    Check(endEngine.State.Down==2&&endEngine.State.YardsToGo==7&&endEngine.State.YardsToGoal==35,
        $"undoing the end restores the down and distance ({endEngine.State.Down} & {endEngine.State.YardsToGo}, ball on {endEngine.State.YardsToGoal})");
    Check(endEngine.State.Period==3&&!endEngine.State.GameEnded&&endEngine.State.ClockRunning,
        "undoing the end restores the period, the running clock and the live game");
}

// An end recorded twice — the clock expiring, then the operator's End Game settling the record —
// still undoes to a live game with the clock, the down, the distance and the period intact.
{
    var twiceEngine=new GameEngine();
    twiceEngine.NewGame("football");
    twiceEngine.SetClock(225);
    twiceEngine.SetDown(3);
    twiceEngine.State.YardsToGo=4;
    twiceEngine.State.YardsToGoal=28;
    twiceEngine.State.Period=4;
    twiceEngine.SetPossession(false);   // records a step of the live game
    var liveSeconds=twiceEngine.State.ClockSeconds;
    // The clock runs out on its own and marks the game final before any End Game press.
    twiceEngine.State.GameEnded=true;
    twiceEngine.State.ClockMessage=GameClockMessage.EndOfRegulation;
    twiceEngine.State.ClockRunning=false;
    twiceEngine.EndGame();
    Check(twiceEngine.UndoEndGame(),"an end recorded twice still undoes");
    Check(!twiceEngine.State.GameEnded&&twiceEngine.State.ClockMessage!=GameClockMessage.Final,
        "undoing a double-recorded end makes the game live again");
    Check(twiceEngine.State.ClockSeconds==liveSeconds&&twiceEngine.State.Down==3
        &&twiceEngine.State.YardsToGo==4&&twiceEngine.State.Period==4,
        $"undoing the end restores the clock, down, distance and period ({twiceEngine.State.ClockSeconds}s, {twiceEngine.State.Down} & {twiceEngine.State.YardsToGo}, period {twiceEngine.State.Period})");
}

// Stage 3 content is one show document: the brand kit, gallery templates, storyboard, sponsors and
// effects survive a save, and a portable pack brings its layouts and images to another machine.
{
    var contentPath=Path.Combine(Path.GetTempPath(),$"content-{Guid.NewGuid():N}.json");
    var packPath=Path.Combine(Path.GetTempPath(),$"content-{Guid.NewGuid():N}.spk");
    var assetPath=Path.Combine(Path.GetTempPath(),$"sponsor-{Guid.NewGuid():N}.png");
    try
    {
        Check(ContentTemplateCatalog.All.Count>=10,"the content gallery offers templates across the broadcast slots");
        Check(ContentTemplateCatalog.Slots.Contains("Scorebug")&&ContentTemplateCatalog.Slots.Contains("Lower third")
            &&ContentTemplateCatalog.Slots.Contains("Comparison")&&ContentTemplateCatalog.Slots.Contains("Sponsor"),
            "the gallery is grouped by slot, not only by sport");
        Check(ContentTemplateCatalog.Sports.Contains("Basketball")&&ContentTemplateCatalog.Sports.Contains("Hockey")
            &&ContentTemplateCatalog.All.First(template=>template.Id==ScorebugPresets.Classic).Sports.Count>2,
            "the gallery carries real sport groups, not one generic sport");
        Check(ScorebugPresets.Build("comparison").Elements.Any(element=>element.BrandRole==BrandRole.Primary),
            "a new game can start from a gallery template outside the old preset list");
        var catalog=new ScorebugCatalog(contentPath);
        var brand=new BrandKit{Name="Venue",Primary="#FF123456",Accent="#FFABCDEF",Background="#FF101820",Text="#FFF0F0F0",Wordmark="VENUE"};
        catalog.SaveBrand(brand);
        var index=catalog.AddTemplate("comparison");
        var layout=catalog.Layout;
        Check(index>=0&&layout.Elements.Count>4,"a template opens from the gallery into the active display");
        Check(layout.Elements.Any(element=>element.BrandRole==BrandRole.Primary&&element.Foreground==brand.Primary),
            "a gallery template takes its marked colors from the show brand kit");
        Check(layout.UseBrandBackground&&layout.Background==brand.Background,
            "a full-frame template takes the brand background");
        catalog.Storyboard.Scenes.Add(new StoryboardScene{Name=layout.Name,LayoutId=layout.Id,Transition=LayoutTransition.Fade,TransitionSeconds=0.75,HoldSeconds=4});
        catalog.SaveStoryboard(catalog.Storyboard);
        catalog.SaveSponsors([new SponsorSlot{Name="Presenting partner",Tag="Presenting sponsor"}]);
        catalog.Update(edit=>edit.Elements[0].Effect=LayerEffectKind.Glow);
        var reloaded=new ScorebugCatalog(contentPath);
        Check(reloaded.Brand.Name=="Venue"&&reloaded.Brand.Primary==brand.Primary,"the brand kit is saved with the show");
        Check(reloaded.Storyboard.Scenes.Count==1&&reloaded.Storyboard.Scenes[0].TransitionSeconds==0.75,
            "the storyboard sequence and its transitions are saved with the show");
        Check(reloaded.Sponsors.Count==1&&reloaded.Sponsors[0].Tag=="Presenting sponsor","sponsor slots are saved with the show");
        Check(reloaded.Layout.Elements[0].Effect==LayerEffectKind.Glow,"a layer effect survives a save and reopen");
        var timelineLayout=reloaded.Layout;
        var timelineId=timelineLayout.Elements[0].Id;
        reloaded.UpdateLayout(timelineLayout.Id,edit=>{
            var element=edit.Elements[0];element.TimelineIn=1;element.TimelineOut=3;
        });
        reloaded.SetLayerEffect(null,timelineLayout.Id,timelineId,LayerEffectKind.Blur,0.7,"#FFFF0000");
        Check(reloaded.Layout.Elements[0].TimelineIn==1&&reloaded.Layout.Elements[0].TimelineOut==3
            &&reloaded.Layout.Elements[0].Effect==LayerEffectKind.Blur
            &&Math.Abs(reloaded.Layout.Elements[0].EffectAmount-0.7)<0.001,
            "a layer keeps editable in/out points and a cue can set its real WPF effect");
        var sceneDisplay=reloaded.FindDisplayOfLayout(reloaded.Storyboard.Scenes[0].LayoutId)!;
        var beforePublish=reloaded.PublishedElapsedSeconds(sceneDisplay.Id);
        Check(reloaded.PublishStoryboardScene(reloaded.Storyboard.Scenes[0]),"a storyboard scene publishes its layout");
        Check(reloaded.PublishedElapsedSeconds(sceneDisplay.Id)<=beforePublish+0.01,
            "publishing a scene restarts the layer timeline");

        File.WriteAllBytes(assetPath,[137,80,78,71,13,10,26,10]);
        var display=reloaded.SnapshotDisplay(0)!;
        display.Layouts[0].Elements[0].ImagePath=assetPath;
        reloaded.Brand.LogoPath=assetPath;
        reloaded.SaveBrand(reloaded.Brand);
        var pack=new ContentPack
        {
            Name="Venue pack", Brand=reloaded.Brand.Copy(), Storyboard=reloaded.Storyboard.Copy(),
            Displays=[display],             Sponsors=reloaded.Sponsors.Select(slot=>slot.Copy()).ToList(),
            Fonts=["Segoe UI"], FontFiles=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){["Packed Font"]=assetPath}
        };
        ContentPacks.Export(packPath,pack);
        Check(File.Exists(packPath)&&new FileInfo(packPath).Length>0,"a content pack writes to one portable file");
        var imported=ContentPacks.Import(packPath);
        Check(imported.Pack.Displays.Count==1&&imported.Pack.Displays[0].Layouts.Count==display.Layouts.Count,
            "a content pack brings its layouts back");
        Check(imported.RestoredAssets.Count>=1&&imported.Pack.Displays[0].Layouts[0].Elements[0].ImagePath is { } restoredImage&&File.Exists(restoredImage),
            "a content pack restores embedded images on the importing machine");
        Check(imported.Pack.Brand.LogoPath is { } logo&&File.Exists(logo),"a content pack restores the brand logo too");
        Check(imported.RestoredFonts.Count==1&&File.Exists(imported.RestoredFonts["Packed Font"]),
            "a content pack carries imported font files to the importing machine");
    }
    finally
    {
        foreach(var contentFile in new[]{contentPath,packPath,assetPath}) try{if(File.Exists(contentFile))File.Delete(contentFile);}catch{}
    }
}

// ---------- data and distribution ----------
{
    var feedEngine=new GameEngine();feedEngine.NewGame("basketball");
    var feed=new DataFeed{Kind=DataFeedKind.Json,Name="League and weather"};
    feed.Values=DataFeedParser.Parse(DataFeedKind.Json,"""{"game":{"home":7,"away":5,"clock":"02:15"},"weather":{"summary":"Cloudy 18°"}}""").ToList();
    feed.Mappings.Add(new DataFeedMapping{Key="game.home",Target=DataFeedTarget.HomeScore});
    feed.Mappings.Add(new DataFeedMapping{Key="game.away",Target=DataFeedTarget.AwayScore});
    feed.Mappings.Add(new DataFeedMapping{Key="game.clock",Target=DataFeedTarget.GameClock});
    feed.Mappings.Add(new DataFeedMapping{Key="weather.summary",Target=DataFeedTarget.CustomValue,CustomName="Weather"});
    Check(DataFeedApplier.Apply(feedEngine,feed)==4,"a JSON feed maps score, clock and a text custom value");
    Check(feedEngine.State.HomeScore==7&&feedEngine.State.AwayScore==5&&feedEngine.State.ClockSeconds==135,
        "mapped scores and MM:SS clock reach the game state");
    Check(feedEngine.State.Stats.Any(stat=>stat.Name=="Weather"&&stat.Display.Contains("Cloudy")),
        "a weather or sponsor feed can print text in a custom value");
    var csv=DataFeedParser.Parse(DataFeedKind.Csv,"home,away\n7,5\n6,4");
    Check(csv.Any(value=>value.Key=="home"&&value.Value=="7")&&csv.Any(value=>value.Key=="1.away"&&value.Value=="4"),
        "CSV feeds expose the first row by header and later rows by row.column");
    var xml=DataFeedParser.Parse(DataFeedKind.Xml,"<game><home>7</home><clock>02:15</clock></game>");
    Check(xml.Any(value=>value.Key=="game.home"&&value.Value=="7"),"XML feeds flatten elements into mapped paths");
    var manual=DataFeedParser.Parse(DataFeedKind.Manual,"HomeScore=12\nWeather=Clear");
    Check(manual.Any(value=>value.Key=="HomeScore"&&value.Value=="12"),"manual feeds accept typed key=value rows");

    var venueFile=Path.Combine(Path.GetTempPath(),$"venue-{Guid.NewGuid():N}.json");
    var venueCatalogFile=Path.Combine(Path.GetTempPath(),$"venue-catalog-{Guid.NewGuid():N}.json");
    try
    {
        var venueStore=new VenueStore(venueFile);
        var venueCatalog=new ScorebugCatalog(venueCatalogFile);
        var playlist=venueStore.AddPlaylist("Halftime rotation");
        playlist.Items.Add(new VenuePlaylistItem{Kind=VenueItemKind.Layout,LayoutId=venueCatalog.Layout.Id,Label="Halftime",Seconds=1});
        playlist.Items.Add(new VenuePlaylistItem{Kind=VenueItemKind.Layout,LayoutId=venueCatalog.Layout.Id,Label="Sponsor",Seconds=1,Sponsor="Acme"});
        var venue=new VenueEngine(venueCatalog,feedEngine,venueStore);
        var now=DateTimeOffset.Now;
        Check(venue.BeginPlaylist(playlist.Id,now),"a venue playlist starts on the local machine");
        Check(venue.State.Proof.Count==1&&venue.State.Proof[0].DisplayName.Length>0,
            "playing a layout writes a proof-of-play line with its display");
        venue.Tick(now.AddSeconds(2));
        Check(venue.State.Proof.Count==2&&venue.ActiveItem?.Sponsor=="Acme",
            "a rotation advances to its next weighted item and records the sponsor");
        Check(venue.SponsorTotals().Any(row=>row.Sponsor=="Acme"),"sponsor proof totals aggregate by package");
        var schedule=venueStore.AddSchedule("Second half only");
        schedule.PlaylistId=playlist.Id;
        schedule.Conditions.Add(new AutomationCondition{Field=AutomationField.Period,Operator=AutomationOperator.Equal,Value=2});
        feedEngine.SetPeriod(1);
        Check(!venue.IsDue(schedule,now,feedEngine.State),"a schedule with a live condition waits until the condition matches");
        feedEngine.SetPeriod(2);
        Check(venue.IsDue(schedule,now,feedEngine.State),"a live-data condition releases its schedule when the game reaches that period");
        schedule.LastRunAt=now;
        Check(!venue.IsDue(schedule,now.AddSeconds(1),feedEngine.State),"a schedule cannot fire twice in the same instant");
        venueStore.Save();
        var reloadedVenue=VenueStore.Load(venueFile);
        Check(reloadedVenue.State.Playlists.Count==1&&reloadedVenue.State.Schedules.Count==1,
            "playlists, schedules and proof survive a venue save and reopen");
        Check(venue.ProofCsv().Contains("Halftime")&&venue.ProofCsv().Contains("Acme"),"proof of play exports as CSV with sponsor lines");
    }
    finally
    {
        foreach(var venuePath in new[]{venueFile,venueCatalogFile}) try{if(File.Exists(venuePath))File.Delete(venuePath);}catch{}
    }
}

// Stage 6 planning starts with one normalized broadcast profile per layout, safe defaults for a
// show saved before the profile existed, and replay metadata that survives a round-trip.
{
    var profile=new BroadcastProfile{Standard="not-a-standard",SafeActionPercent=120,SafeTitlePercent=10,KeyColor="green"};
    profile.Normalize();
    Check(profile.Standard=="1080p60"&&profile.Raster.Width==1920&&profile.Raster.Height==1080,
        "an unknown broadcast standard falls back to 1080p60");
    var fourKLayout=new ScorebugLayout{Width=3840,Height=2160};
    var fourKProfile=new BroadcastProfile{Standard="2160p60"};
    Check(BroadcastStandards.FrameSize(fourKProfile,fourKLayout)==(3840,2160)
        &&BroadcastStandards.FrameSize(new BroadcastProfile{Standard="1080p60"},fourKLayout)==(3840,2160)
        &&BroadcastStandards.FrameSize(fourKProfile,new ScorebugLayout{Width=1280,Height=720})==(1280,720)
        &&BroadcastStandards.FrameSize(new BroadcastProfile{Standard="720p60"},new ScorebugLayout{Width=1280,Height=720})==(1280,720)
        &&BroadcastStandards.FrameSize(fourKProfile,null)==(3840,2160),
        "a layout sets the live raster up and down, and a display raster is only the fallback");
    Check(profile.SafeActionPercent==100&&profile.SafeTitlePercent==40,
        $"safe areas are clamped and the title box cannot exceed the action box ({profile.SafeActionPercent}/{profile.SafeTitlePercent})");
    Check(profile.KeyColor=="#FF00B140","an invalid chroma key color falls back to the default green");
    var oldDisplay=new ScorebugDisplay();
    oldDisplay.Broadcast.Normalize();
    Check(oldDisplay.Broadcast.Standard=="1080p60","a display has a normalized broadcast channel before it is edited");
    var channelCatalog=new ScorebugCatalog();
    var channelId=channelCatalog.ActiveDisplay.Id;
    channelCatalog.UpdateDisplay(channelId,display=>{display.Broadcast.Standard="720p50";display.Broadcast.SafeTitlePercent=70;});
    Check(channelCatalog.FindDisplay(channelId)!.Broadcast.Standard=="720p50",
        "a broadcast channel is saved on the display, not on one of its layouts");
    var settings=new BroadcastSettings
    {
        Destinations=[
            new BroadcastDestination{Id="same",Name="Stream",Kind=BroadcastDestinationKind.Stream},
            new BroadcastDestination{Id="same",Name="Router",Kind=BroadcastDestinationKind.FillKey}
        ],
        PreferredPort=80
    };
    settings.Normalize();
    Check(settings.Destinations.Select(destination=>destination.Id).Distinct().Count()==2,
        "broadcast destination ids are made unique before they are used as URLs");
    Check(settings.PreferredPort==1024,"a broadcast port below 1024 is raised to the safe range");
    var selection=new ReplaySelection{CameraIndex=-2,MarkInBack=2,MarkOutBack=8,Rating=9,Tags=[]};
    selection.Normalize(30);
    Check(selection.MarkInBack==8&&selection.MarkOutBack==2&&Math.Abs(selection.Duration-6)<0.001,
        "a replay selection orders its in and out points and keeps the marked duration");
    Check(selection.Rating==5&&selection.CameraIndex==0&&selection.Tags.SequenceEqual(["REPLAY"]),
        "replay rating, camera and tags are clamped to usable values");
    selection.SetTags("Highlight, highlight; Save | ");
    Check(selection.Tags.SequenceEqual(["Highlight","Save"]),"replay tags are de-duplicated and split consistently");
}

// Stage 6.5: step keys hold their value, a storyboard scene can carry a hand-over built in the
// Transition Builder, feeds can write a named player's stat, and the data export carries the
// whole game rather than only the score.
{
    var stepTrack=new MotionTrack(MotionTarget.X,(0,0),(1,400));
    stepTrack.Keys[1].Ease=MotionEase.Step;
    Check(Math.Abs((stepTrack.ValueAt(0.5)??-1))<0.001&&Math.Abs((stepTrack.ValueAt(1)??-1)-400)<0.001,
        "a step key holds the previous value and jumps at its own time");
    Check(Math.Abs(MotionCurves.Apply(0.5,MotionEase.Linear)-0.5)<0.001&&Math.Abs(MotionCurves.Apply(0.5,MotionEase.Step))<0.001,
        "linear easing still interpolates while a step stays on the previous key");

    var sceneCatalog=new ScorebugCatalog();
    var sceneLayout=sceneCatalog.Layout;
    var customClip=MotionClip.TransitionPreset("Wipe left");
    customClip.Name="Custom wipe";
    var scene=new StoryboardScene{Name="Hand-over",LayoutId=sceneLayout.Id,Transition=LayoutTransition.Fade,TransitionSeconds=0.5,TransitionClip=customClip};
    Check(sceneCatalog.PublishStoryboardScene(scene),"a storyboard scene with a custom hand-over publishes");
    var published=sceneCatalog.Displays.SelectMany(display=>display.Layouts)
        .First(layout=>layout.Id==sceneLayout.Id);
    Check(published.PublishedMotion?.Clip is { } applied&&applied.Name=="Custom wipe"
        &&Math.Abs((published.PublishedMotion?.Seconds??0)-customClip.TotalSeconds)<0.001
        &&published.TransitionClip is null,
        "a custom transition reaches the take with its own length and leaves the layout's design alone");
    sceneCatalog.PublishStoryboardScene(new StoryboardScene{LayoutId=sceneLayout.Id,Transition=LayoutTransition.Cut,TransitionSeconds=0});
    Check(published.PublishedMotion?.Clip is null&&published.PublishedMotion?.Transition==LayoutTransition.Cut
        &&published.TransitionClip is null,"choosing a built-in transition clears the take's custom hand-over");

    var playerMapping=new DataFeedMapping{Key="player.yards",Target=DataFeedTarget.HomePlayerStat,CustomName="Yards"};
    Check(playerMapping.IsPlayerStat&&DataFeedLabels.TouchesPlayer(playerMapping.Target)
        &&DataFeedLabels.Targets.Contains(DataFeedTarget.HomePlayerStat)
        &&playerMapping.Label.Contains("Yards"),
        "value mapping offers a named player stat as a target");

    var exportEngine=new GameEngine();
    exportEngine.NewGame("basketball");
    exportEngine.SetScore(home:true,21);
    var exportStat=exportEngine.AddStat("Turnovers");
    exportEngine.SetStatText(exportStat.Id,"7");
    var exportRoster=Roster.Create("Export roster");
    var exportPlayer=exportRoster.AddPlayer();
    exportPlayer.Number=9;
    exportPlayer.Name="Jones";
    exportPlayer.SetStat("Yards",184);
    var exportRows=GameDataExport.Rows(exportEngine.State,[exportRoster]);
    Check(exportRows.Any(row=>row.Group=="Custom values"&&row.Key=="Turnovers"&&row.Value=="7"),
        "the data export carries every custom value");
    Check(exportRows.Any(row=>row.Group.Contains("Jones")&&row.Key=="Yards"&&row.Value=="184"),
        "the data export carries each player's stats");
    Check(exportRows.Any(row=>row.Group=="Sport values"),"the data export carries the sport's own values");
    var exportCsv=GameDataExport.Csv(exportEngine.State,[exportRoster]);
    Check(exportCsv.StartsWith("Group,Key,Value")&&exportCsv.Contains("Jones"),
        "the CSV export has a header and roster rows");
    var exportJson=GameDataExport.Json(exportEngine.State,[exportRoster]);
    Check(exportJson.Contains("\"Custom values\"")&&exportJson.Contains("Yards"),
        "the JSON export groups the same rows");
}

// The remade timeline: each item can carry its own start time instead of only its slot in the
// order, and a scale track grows a shape from a small first key to a full last one.
{
    var timelineClip=MotionClip.TransitionPreset("Slide");
    timelineClip.ItemStagger=0.2;
    timelineClip.PieceOrder=["a","b","c"];
    Check(Math.Abs(timelineClip.StartFor("a",0))<0.001&&Math.Abs(timelineClip.StartFor("b",1)-0.2)<0.001,
        "an item without its own start keeps the order and gap");
    timelineClip.ItemStarts["b"]=1.4;
    Check(Math.Abs(timelineClip.StartFor("b",1)-1.4)<0.001&&Math.Abs(timelineClip.StartFor("c",2)-0.4)<0.001,
        "an item with its own start ignores its ordered slot while the others keep theirs");
    timelineClip.ItemStarts["late"]=99;
    timelineClip.ItemStarts[" "]=3;
    timelineClip.Normalize();
    Check(timelineClip.ItemStarts.Count==2&&!timelineClip.ItemStarts.Keys.Any(id=>id.Trim().Length==0)
        &&Math.Abs(timelineClip.ItemStarts["late"]-30)<0.001,
        "per-item start times are clamped to the timeline and blank ids are dropped");
    var timelineCopy=timelineClip.Copy();
    Check(timelineCopy.ItemStarts.TryGetValue("late",out var copiedStart)&&Math.Abs(copiedStart-30)<0.001,
        "per-item start times survive a copy, and so a save");
    var scaleTrack=new MotionTrack(MotionTarget.Scale,(0,0.2),(1,1));
    var halfScale=scaleTrack.ValueAt(0.5)??-1;
    Check(Math.Abs((scaleTrack.ValueAt(0)??0)-0.2)<0.001&&Math.Abs((scaleTrack.ValueAt(1)??0)-1)<0.001
        &&halfScale>0.2&&halfScale<1,
        "a scale track expands a shape from its first key to its last");

    // A whole-graphic key is a default, not an override. The operator's report was that every item
    // still appeared and disappeared together after a row was dragged later: the graphic-wide
    // opacity track was played on top of each item's own keys, so it won every time.
    var scopePhase=new MotionPhase("Enter",1)
    {
        Tracks=
        [
            new MotionTrack(MotionTarget.Opacity,(0,1),(1,0)),
            new MotionTrack(MotionTarget.X,(0,0),(1,40)){PieceId="home"},
            new MotionTrack(MotionTarget.Opacity,(0,0),(1,1)){PieceId="home"}
        ]
    };
    var homeTracks=scopePhase.TracksFor("home");
    Check(homeTracks.Count(track=>track.Target==MotionTarget.X)==1
        &&homeTracks.Count(track=>track.Target==MotionTarget.Opacity)==1
        &&homeTracks.Single(track=>track.Target==MotionTarget.Opacity).PieceId=="home",
        "an item's own opacity keys win over the whole-graphic fade instead of being played over by it");
    var wholeTracks=scopePhase.TracksFor("");
    Check(wholeTracks.Count==1&&wholeTracks[0].Target==MotionTarget.Opacity
        &&string.IsNullOrWhiteSpace(wholeTracks[0].PieceId),
        "the whole-graphic row still plays only its own keys and never one item's keys");
    Check(scopePhase.TracksFor("clock").Count==1
        &&scopePhase.TracksFor("clock")[0].Target==MotionTarget.Opacity,
        "an item with no keys of its own still follows the whole-graphic keys");
    var colorScope=new MotionPhase("Enter",1)
    {
        Colors=
        [
            new ColorTrack(MotionColorRole.Text,(0,"#FFFFFFFF"),(1,"#FF38D7A3")),
            new ColorTrack(MotionColorRole.Text,(0,"#FFFF0000"),(1,"#FF0000FF")){PieceId="home"}
        ]
    };
    Check(colorScope.ColorsFor("home").Count==1&&colorScope.ColorsFor("home")[0].PieceId=="home"
        &&colorScope.ColorsFor("clock").Count==1&&colorScope.ColorsFor("clock")[0].PieceId=="",
        "an item's color key wins over the whole-graphic color of the same role");

    // The timeline has to cover a row dragged later, or the scrubber can never reach its end.
    var spanClip=MotionClip.NewTransition("Span");
    spanClip.ItemStagger=0.2;
    spanClip.PieceOrder=["a","b"];
    spanClip.ItemStarts["b"]=1.5;
    Check(Math.Abs(spanClip.LongestStart(["b","stranger"])-1.5)<0.001
        &&Math.Abs(spanClip.LongestStart(["stranger"]))<0.001,
        "the longest start follows a row's own time and ignores an item that is not on the timeline");
    Check(Math.Abs(spanClip.TimelineSeconds-(spanClip.TotalSeconds+1.5))<0.001,
        "the timeline end includes a row dragged later, so the whole clip can be scrubbed");
}

// A hand-over carries text, logos and shapes. A video box is a layout element made in the Display
// Studio, so a clip that still carries one from an older build drops it instead of leaving an
// unplaced empty plate in the middle of the transition. It still arrives differently for +3 and +6
// while the untriggered take stays default.
{
    var retiredClip=MotionClip.NewTransition("Legacy hand-over");
    retiredClip.Pieces.Add(new MotionPiece{Name="Old video box",Kind=(MotionPieceKind)3,X=120,Y=80,Width=480,Height=270});
    retiredClip.Pieces.Add(new MotionPiece{Name="Strap"});
    retiredClip.Normalize();
    Check(retiredClip.Pieces.Count==1&&retiredClip.Pieces[0].Name=="Strap"
        &&!retiredClip.Summary.Contains("video",StringComparison.OrdinalIgnoreCase),
        "a clip drops a legacy video box, so a hand-over carries only text, logos and shapes");
    var retiredFile=MotionFiles.Parse(MotionFiles.Serialize(retiredClip),MotionKind.Transition);
    Check(retiredFile is not null&&retiredFile.Pieces.Count==1&&retiredFile.Pieces[0].Name=="Strap",
        "a .spt export of a clip that carried a video box keeps the pieces it can still draw");

    var takeTransition=MotionClip.NewTransition("Score hand-overs");
    var defaultEnter=takeTransition.EnterPhase!;
    var sixEnter=defaultEnter.Copy();sixEnter.Name="Enter +6";sixEnter.TriggerAmount=6;
    takeTransition.Phases.Add(sixEnter);
    var defaultExit=takeTransition.ExitPhase!;
    var threeExit=defaultExit.Copy();threeExit.Name="Exit +3";threeExit.TriggerAmount=3;
    takeTransition.Phases.Add(threeExit);
    takeTransition.Normalize();
    Check(ReferenceEquals(takeTransition.EnterPhaseFor(6,true),sixEnter),
        "a +6 switch plays the transition's own +6 arrival take");
    Check(ReferenceEquals(takeTransition.EnterPhaseFor(3,true),defaultEnter),
        "a +3 switch with no arrival take keeps the layout's default transition");
    Check(ReferenceEquals(takeTransition.ExitPhaseFor(3,true),threeExit),
        "a +3 switch plays its own departure take");
    Check(ReferenceEquals(takeTransition.ExitPhaseFor(6,true),defaultExit),
        "the untriggered departure stays the default for every other score");
    Check(sixEnter.Leg=="Enter"&&threeExit.Leg=="Exit",
        "a take names its own leg, so a +6 arrival is never mistaken for a departure");
}


// Layout states and groups: one layout can hold several looks, a group behaves as one layer, and a
// state carries the hand-over it was captured with, so a clock can dissolve out and the next move in.
{
    var stateFile=Path.Combine(Path.GetTempPath(),$"sp-states-{Guid.NewGuid():N}.spd");
    try
    {
        var catalog=new ScorebugCatalog(stateFile);
        var layout=catalog.Layout;
        layout.Elements[0].GroupId="stat-group";
        layout.Elements[1].GroupId="stat-group";
        layout.GroupNames["stat-group"]="Stat panel";
        Check(layout.Groups().Count==1&&layout.GroupNameOf("stat-group")=="Stat panel",
            "a Display Studio group reads as one named layer");
        layout.Elements[0].Visible=false;
        layout.Elements[1].X=40;
        layout.Elements[1].Y=60;
        layout.Transition=LayoutTransition.Fade;
        layout.TransitionSeconds=0.4;
        Check(catalog.SaveLayoutState(layout.Id,"Clock only"),"a layout state captures the current look");
        var state=layout.States[0];
        Check(state.Layers.Count==layout.Elements.Count&&state.Name=="Clock only"&&state.Seconds>0.3,
            "a state keeps a layer entry for every item, its name and its dissolve time");
        layout.Elements[0].Visible=true;
        layout.Elements[1].X=500;
        layout.Transition=LayoutTransition.Cut;
        Check(catalog.ApplyLayoutState(layout.Id,state.Id),"a layout state can be taken");
        Check(!layout.Elements[0].Visible&&Math.Abs(layout.Elements[1].X-40)<0.001&&Math.Abs(layout.Elements[1].Y-60)<0.001,
            "taking a state restores visibility and the moved clock position");
        Check(layout.Transition==LayoutTransition.Fade&&Math.Abs(layout.TransitionSeconds-0.4)<0.001,
            "a state brings back the hand-over it was saved with");
        Check(catalog.SetGroupVisible(layout.Id,"stat-group",true)
            &&layout.Elements[0].Visible&&layout.Elements[1].Visible,
            "a group can be turned on as one layer");
        var copy=layout.Copy("State copy");
        Check(copy.States.Count==1&&copy.States[0].Layers.Count==copy.Elements.Count
            &&copy.States[0].Layers.All(layer=>copy.Elements.Any(element=>element.Id==layer.ElementId)),
            "a duplicated layout remaps its state layers to the fresh element ids");
        // Main is the designed look: it is kept beside the states and always comes back first.
        Check(layout.MainState is not null&&Math.Abs((layout.MainState.Layers.First(layer=>layer.ElementId==layout.Elements[0].Id).X??0)
                -layout.Elements[0].X)<0.001,"adding a state keeps the designed look as Main");
        Check(!catalog.RenameLayoutState(layout.Id,ScorebugLayout.MainStateId,"Nope")
            &&!catalog.RemoveLayoutState(layout.Id,ScorebugLayout.MainStateId),
            "Main cannot be renamed or removed");
        layout.Elements[0].Visible=true;
        layout.Elements[1].X=500;
        Check(catalog.ApplyLayoutState(layout.Id,ScorebugLayout.MainStateId)
            &&!layout.Elements[0].Visible&&Math.Abs(layout.Elements[1].X-40)<0.001,
            "taking Main restores the designed look");
        // A state made in Display Studio keeps its own hand-over and can be updated, added and removed.
        Check(catalog.AddLayoutState(layout.Id,"Stats too",out var addedState)&&addedState.Length>0
            &&layout.States.Count==2,"Display Studio can add another state");
        Check(catalog.SetLayoutStateTransition(layout.Id,addedState,LayoutTransition.Zoom,0.8)
            &&layout.StateFor(addedState) is {Transition:LayoutTransition.Zoom,Seconds:0.8},
            "a state keeps the hand-over chosen for it");
        layout.Elements[1].Y=20;
        Check(catalog.UpdateLayoutState(layout.Id,addedState)
            &&layout.StateFor(addedState)!.Layers.First(layer=>layer.ElementId==layout.Elements[1].Id).Y==20,
            "update recaptures the current look into a state");
        // A state is the whole look, not only a visibility list: two states can carry different
        // text and colors, and each one updates independently of the other.
        layout.Elements[0].Content="FIRST LOOK";
        layout.Elements[0].Foreground="#FFFF0000";
        Check(catalog.UpdateLayoutState(layout.Id,state.Id),"the first state can be updated on its own");
        Check(catalog.AddLayoutState(layout.Id,"Second look",out var secondState)&&secondState.Length>0,
            "a second state can be added from the changed design");
        layout.Elements[0].Content="SECOND LOOK";
        layout.Elements[0].Foreground="#FF00FF00";
        Check(catalog.UpdateLayoutState(layout.Id,secondState),"the second state can be updated on its own");
        Check(layout.StateFor(state.Id)!.Look!.First(item=>item.Id==layout.Elements[0].Id).Content=="FIRST LOOK"
            &&layout.StateFor(secondState)!.Look!.First(item=>item.Id==layout.Elements[0].Id).Content=="SECOND LOOK",
            "two states keep different text and color instead of sharing the design");
        layout.Elements[0].Content="DESIGN";
        Check(catalog.ApplyLayoutState(layout.Id,state.Id,publish:false)
            &&layout.Elements[0].Content=="FIRST LOOK"&&layout.Elements[0].Foreground=="#FFFF0000",
            "taking a state restores its own text and color");
        Check(catalog.ApplyLayoutState(layout.Id,secondState,publish:false)
            &&layout.Elements[0].Content=="SECOND LOOK"&&layout.Elements[0].Foreground=="#FF00FF00",
            "the other state restores its own look");
        var previewCopy=catalog.CopyLayoutWithState(layout.Id,state.Id)!;
        Check(previewCopy.Elements[0].Content=="FIRST LOOK"&&layout.Elements[0].Content=="SECOND LOOK",
            "a staged preview copy applies a state without changing the layout on air");
        // A score change with no row of its own plays the layout default, so a +2 still animates on a
        // layout that only designs +3 and +6.
        layout.SetScoreAnimation(3,MotionClip.ScoreAnimationPreset("Pop"));
        layout.DefaultScoreAnimation=MotionClip.ScoreAnimationPreset("Fade");
        Check(layout.ScoreMotionFor(3)?.Name=="Pop"&&layout.ScoreMotionFor(2)?.Name=="Fade"
            &&layout.ScoreMotionFor(-3)?.Name=="Fade",
            "a score value without its own rule plays the default motion");
        // A hand-over belongs to a state pair: one clip can join several pairs, and the pair wins
        // over the arriving state's own hand-over.
        var pairClip=MotionClip.TransitionPreset("Dissolve");
        pairClip.Name="Pair swing";
        layout.SetStateTransition(ScorebugLayout.MainStateId,state.Id,pairClip);
        layout.SetStateTransition(state.Id,addedState,pairClip);
        Check(layout.StateTransitions.Count==2
            &&layout.StateTransitionFor(ScorebugLayout.MainStateId,state.Id) is not null
            &&layout.StateTransitionFor(state.Id,addedState) is not null,
            "one clip can join several state pairs");
        Check(catalog.ApplyLayoutState(layout.Id,state.Id)&&layout.ActiveStateId==state.Id
            &&(layout.PublishedMotion is null||layout.PublishedMotion.Clip?.Name=="Pair swing"),
            "taking a state keeps the pair's clip and remembers the state on air");
        Check(catalog.ApplyLayoutState(layout.Id,state.Id,publish:false)&&layout.ActiveStateId==state.Id,
            "a previewed state does not change what is on air");
        layout.StateFor(state.Id)!.SoundPath="cues/state.wav";
        layout.Elements[0].LayerOffSoundPath="cues/layer-off.wav";
        Check(layout.StateFor(state.Id)!.SoundPath=="cues/state.wav"
            &&layout.Elements[0].LayerOffSoundPath=="cues/layer-off.wav"
            &&layout.Copy().Elements[0].LayerOffSoundPath=="cues/layer-off.wav",
            "a state and a layer keep their own sounds through a copy");
        Check(catalog.RemoveLayoutState(layout.Id,secondState),"the second state can be removed");
        Check(catalog.RemoveLayoutState(layout.Id,addedState)&&layout.States.Count==1,
            "a saved state can be removed");
        // Bigger scores can finish faster: the same take plays at the pace picked for that score.
        var speedClip=MotionClip.AnimationPreset("Pop");
        speedClip.ScoreSpeeds.Add(new ScoreSpeedRule{Amount=3,Seconds=2});
        speedClip.ScoreSpeeds.Add(new ScoreSpeedRule{Amount=6,Seconds=1});
        speedClip.Normalize();
        Check(Math.Abs(speedClip.SecondsForScore(6).GetValueOrDefault()-1)<0.001&&Math.Abs(speedClip.SecondsForScore(-6).GetValueOrDefault()-1)<0.001,
            "a score-speed row sets the length for that score, including a correction");
        Check(Math.Abs(speedClip.SpeedForScore(3,2)-1)<0.001&&speedClip.SpeedForScore(6,2)>1.9,
            "a two-second take plays normally for +3 and twice as fast for +6");
        Check(Math.Abs(speedClip.SpeedForScore(3,0.4,5)-0.08)<0.001
            &&Math.Abs(speedClip.SpeedForScore(3,5,0.25)-20)<0.001,
            "a score rule's long or short second value keeps its exact playback rate");
        Check(speedClip.SecondsForScore(2) is null,"an unlisted score keeps the take's authored length");
        var reopened=new ScorebugCatalog(stateFile);
        var reopenedLayout=reopened.Layout;
        Check(reopenedLayout.States.Count==1&&reopenedLayout.States[0].Name=="Clock only"
            &&reopenedLayout.MainState is not null
            &&reopenedLayout.GroupNames.ContainsKey("stat-group"),
            "states, Main and group names survive a save and reopen");
    }
    finally { try{if(File.Exists(stateFile))File.Delete(stateFile);}catch{} }
}

// Imported textures and part motion: a picture can be the surface of a plate or the fill of the
// text, and a layer or group leaves and arrives on its own motion instead of snapping.
{
    var textureFile=Path.Combine(Path.GetTempPath(),$"sp-texture-{Guid.NewGuid():N}.spd");
    var pictureFile=Path.Combine(Path.GetTempPath(),$"sp-texture-{Guid.NewGuid():N}.png");
    try
    {
        // Only the file has to exist for the texture to be usable; the painter reads the picture.
        File.WriteAllBytes(pictureFile,[0x89,0x50,0x4E,0x47]);
        var texture=new ScorebugTexture{Enabled=true,Kind="Image",ImagePath=pictureFile,ImageStretch="Tile"};
        texture.Normalize();
        Check(texture.HasImage&&texture.ImageStretch=="Tile",
            "an imported texture keeps its picture and how it fills the box");
        var beforeFill=texture.Signature();
        texture.ImageStretch="Fit";
        Check(beforeFill!=texture.Signature(),
            "changing how the picture fills the box rebuilds the brush instead of reusing the old one");
        texture.ImageStretch="Tile";
        Check(texture.Copy().ImagePath==pictureFile&&texture.Copy().ImageStretch=="Tile",
            "a copied texture keeps its imported picture");
        var unknownFill=new ScorebugTexture{Enabled=true,ImageStretch="Stretch to the moon"};
        unknownFill.Normalize();
        Check(unknownFill.ImageStretch=="Fill","an unknown picture fill falls back to Fill");

        // A texture is usually painted elsewhere. Targa is read here, including a bottom-up origin
        // and a run-length block, and OpenEXR is read here too, in the compressions a texture is
        // normally saved with.
        var tga24=new byte[18+2*2*3];
        tga24[2]=2; tga24[12]=2; tga24[14]=2; tga24[16]=24;
        // File order is bottom-left first: (B,G,R) triples.
        byte[] tgaSamples=[10,20,30, 40,50,60, 70,80,90, 100,110,120];
        tgaSamples.CopyTo(tga24,18);
        var tgaPicture=TexturePictures.DecodeTga(tga24)!;
        Check(tgaPicture is {Width:2,Height:2}
            &&tgaPicture.Pixels[0]==70&&tgaPicture.Pixels[1]==80&&tgaPicture.Pixels[2]==90
            &&tgaPicture.Pixels[8]==10&&tgaPicture.Pixels[10]==30,
            "a bottom-up Targa arrives top row first with its red and blue the right way round");
        var tgaRle=new byte[18+5];
        tgaRle[2]=10; tgaRle[12]=2; tgaRle[14]=1; tgaRle[16]=32; tgaRle[17]=0x20;
        // One run of two identical 32-bit pixels.
        tgaRle[18]=0x81; tgaRle[19]=5; tgaRle[20]=6; tgaRle[21]=7; tgaRle[22]=8;
        var tgaRun=TexturePictures.DecodeTga(tgaRle)!;
        Check(tgaRun.Pixels[0]==5&&tgaRun.Pixels[1]==6&&tgaRun.Pixels[2]==7&&tgaRun.Pixels[3]==8
            &&tgaRun.Pixels[4]==5&&tgaRun.Pixels[7]==8,
            "a run-length Targa repeats its run across the scan line");
        Check(TexturePictures.Load(pictureFile) is null&&TexturePictures.NeedsOwnReader("board.tga"),
            "a texture format another reader owns is not mistaken for a Targa");

        static byte[] BuildExr(byte compression,byte[] pixels)
        {
            var stream=new MemoryStream();
            var writer=new BinaryWriter(stream);
            void Text(string value){writer.Write(System.Text.Encoding.ASCII.GetBytes(value));writer.Write((byte)0);}
            void Attribute(string name,string type,byte[] value)
            {
                Text(name); Text(type); writer.Write(value.Length); writer.Write(value);
            }
            writer.Write(20000630); writer.Write(2);
            var listStream=new MemoryStream();
            var list=new BinaryWriter(listStream);
            foreach(var name in new[]{"B","G","R"})
            {
                list.Write(System.Text.Encoding.ASCII.GetBytes(name)); list.Write((byte)0);
                list.Write(1); // HALF
                list.Write((byte)0); list.Write((byte)0); list.Write((byte)0); list.Write((byte)0);
                list.Write(1); list.Write(1);
            }
            list.Write((byte)0);
            Attribute("channels","chlist",listStream.ToArray());
            Attribute("compression","compression",[compression]);
            var box=new byte[16];
            BitConverter.GetBytes(0).CopyTo(box,0); BitConverter.GetBytes(0).CopyTo(box,4);
            BitConverter.GetBytes(1).CopyTo(box,8); BitConverter.GetBytes(0).CopyTo(box,12);
            Attribute("dataWindow","box2i",box);
            Attribute("lineOrder","lineOrder",[0]);
            writer.Write((byte)0);
            writer.Write((long)stream.Position+8);
            writer.Write(0);
            writer.Write(pixels.Length);
            writer.Write(pixels);
            writer.Flush();
            return stream.ToArray();
        }
        static byte[] ExrPixels()
        {
            // Two pixels: 1.0/0.5/0.0 then 0.0/0.0/1.0, channels alphabetical (B, G, R).
            var raw=new MemoryStream();
            var half=new BinaryWriter(raw);
            foreach(var value in new ushort[]{0x0000,0x3C00, 0x3800,0x0000, 0x3C00,0x0000}) half.Write(value);
            half.Flush();
            return raw.ToArray();
        }
        static byte[] ZipExr(byte[] raw)
        {
            // The encoder's own step: interleave the two halves, then store neighbour differences.
            var scratch=new byte[raw.Length];
            int first=0,second=(raw.Length+1)/2,source=0;
            while(source<raw.Length)
            {
                scratch[first++]=raw[source++];
                if(source<raw.Length) scratch[second++]=raw[source++];
            }
            var previous=(int)scratch[0];
            for(var index=1;index<scratch.Length;index++)
            {
                var difference=(int)scratch[index]-previous+128+256;
                previous=scratch[index];
                scratch[index]=(byte)difference;
            }
            using var packed=new MemoryStream();
            using(var zlib=new System.IO.Compression.ZLibStream(packed,System.IO.Compression.CompressionLevel.Optimal,true)) zlib.Write(scratch);
            return packed.ToArray();
        }
        var exrPlain=TexturePictures.DecodeExr(BuildExr(0,ExrPixels()))!;
        Check(exrPlain is {Width:2,Height:1}
            &&exrPlain.Pixels[0]==0&&Math.Abs(exrPlain.Pixels[1]-188)<2&&exrPlain.Pixels[2]==255
            &&exrPlain.Pixels[4]==255&&exrPlain.Pixels[5]==0&&exrPlain.Pixels[6]==0,
            "an OpenEXR texture is read as sRGB with its channels in alphabetical order");
        var exrZip=TexturePictures.DecodeExr(BuildExr(2,ZipExr(ExrPixels())))!;
        Check(exrZip.Pixels[2]==255&&exrZip.Pixels[0]==0&&exrZip.Pixels[4]==255,
            "a zip-compressed OpenEXR texture decodes to the same pixels");
        Check(TexturePictures.DecodeExr(BuildExr(4,ExrPixels())) is null,
            "an OpenEXR compression this build cannot read is refused instead of painted as noise");
        Check(TexturePictures.FileFilter.Contains("*.tga",StringComparison.Ordinal)
            &&TexturePictures.FileFilter.Contains("*.exr",StringComparison.Ordinal)
            &&TexturePictures.IsSupported("surface.tga")&&TexturePictures.IsSupported("surface.exr")
            &&TexturePictures.IsSupported("surface.jpg"),
            "the texture import offers Targa and OpenEXR beside PNG, JPEG and TIFF");

        // Generic boards: one field each, sent as digits on the wire when the value changes.
        var boardState=new GameState { PlayClockSeconds=40, HomeScore=100, AwayScore=7, ClockSeconds=11*60+59, YardsToGo=7 };
        var playBoard=new ScoreboardOutput { Field=ScoreboardFields.PlayClock, Port="COM3", Digits=2 };
        playBoard.Normalize();
        Check(playBoard.Render(boardState)=="40\r",
            "a two-digit board is sent the play clock as two digits and a carriage return");
        boardState.PlayClockSeconds=5;
        Check(playBoard.Render(boardState)=="05\r","a single-digit play clock is zero-padded for the board");
        var scoreBoard=new ScoreboardOutput { Field=ScoreboardFields.HomeScore, Port="COM4", Digits=3, Prefix="S", Suffix="E", LineEnding="LF" };
        scoreBoard.Normalize();
        Check(scoreBoard.Render(boardState)=="S100E\n","a score board carries the score with its own prefix, suffix and line ending");
        var clockBoard=new ScoreboardOutput { Field=ScoreboardFields.GameClock, Digits=4 };
        Check(clockBoard.Render(boardState)=="1159\r","a four-digit board is sent the game clock as minutes then seconds");
        var shortsBoard=new ScoreboardOutput { Field=ScoreboardFields.HomeScore, Digits=2 };
        Check(shortsBoard.Render(boardState)=="00\r","a board narrower than its value keeps the last digits instead of refusing the number");
        var unrouted=new ScoreboardOutput { Field="NotAField", Port="  " };
        unrouted.Normalize();
        Check(unrouted.Field==ScoreboardFields.PlayClock&&!unrouted.IsWired,
            "an unknown field falls back to the play clock and a board with no port stays unwired");
        Check(ScoreboardFields.All.Count>=12&&ScoreboardFields.All.Any(field=>field.Value==ScoreboardFields.ToGo),
            "the board field list covers clocks, scores, period, timeouts, down and distance");

        var catalog=new ScorebugCatalog(textureFile);
        var layout=catalog.Layout;
        layout.Elements[0].GroupId="part-group";
        layout.Elements[1].GroupId="part-group";
        layout.Elements[0].BackgroundTexture=texture.Copy();
        layout.Elements[0].TextTexture=new ScorebugTexture{Enabled=true,Kind="Image",ImagePath=pictureFile};
        layout.Transition=LayoutTransition.Cut;
        var wipe=MotionClip.TransitionPreset("Wipe left");
        wipe.Name="Part wipe";
        catalog.SaveTransition(wipe);

        Check(catalog.SetPartMotion(layout.Id,true,LayoutTransition.SlideDown,0.55,null)
            &&layout.PartOff is {Transition:LayoutTransition.SlideDown}
            &&Math.Abs(layout.PartOff.Seconds-0.55)<0.001,
            "a layout keeps the motion a part leaves on");
        Check(catalog.SetPartMotion(layout.Id,false,LayoutTransition.Fade,0.4,wipe)
            &&layout.PartOn?.Clip?.Name=="Part wipe",
            "a part can arrive on a clip saved in the Transition Builder");

        var serialBefore=layout.PublishSerial;
        var designTransition=layout.Transition;
        var designSeconds=layout.TransitionSeconds;
        Check(catalog.PublishPartChange(layout.Id,true,edit=>
            {
                foreach(var member in edit.Elements.Where(element=>element.InGroup("part-group"))) member.Visible=false;
            })&&!layout.Elements[0].Visible&&!layout.Elements[1].Visible,
            "taking a group off hides every member and publishes the layout");
        Check(layout.PublishSerial==serialBefore+1
            &&layout.PublishedMotion is {Transition:LayoutTransition.SlideDown}
            &&layout.Transition==designTransition&&Math.Abs(layout.TransitionSeconds-designSeconds)<0.001,
            "the take carries the part motion without rewriting the layout's own hand-over");
        Check(catalog.PublishPartChange(layout.Id,false,edit=>
            {
                foreach(var member in edit.Elements.Where(element=>element.InGroup("part-group"))) member.Visible=true;
            })&&layout.Elements[0].Visible&&layout.PublishedMotion?.Clip?.Name=="Part wipe",
            "a part put back arrives on the custom clip it was given");
        var groupSerialBefore=layout.PublishSerial;
        Check(catalog.PublishPartChanges(layout.Id,true,edit=>
            {
                foreach(var member in edit.Elements.Where(element=>element.InGroup("part-group"))) member.Visible=false;
            })&&layout.PublishSerial==groupSerialBefore+1
            &&layout.Elements.All(element=>element.GroupId=="part-group"?!element.Visible:true)
            &&layout.PublishedMotion is {Transition:LayoutTransition.SlideDown},
            "a multi-layer group take publishes every member as one serial through its part motion");

        // A saved state stamps its own hand-over onto the take, so it animates even though the
        // layout it belongs to never changes identity.
        Check(catalog.SaveLayoutState(layout.Id,"Part look"),"a state can be saved beside a part motion");
        var state=layout.States[0];
        catalog.SetLayoutStateTransition(layout.Id,state.Id,LayoutTransition.Zoom,0.9);
        var stateSerial=layout.PublishSerial;
        Check(catalog.ApplyLayoutState(layout.Id,state.Id)
            &&layout.PublishSerial==stateSerial+1
            &&layout.PublishedMotion is {Transition:LayoutTransition.Zoom},
            "taking a state publishes again with that state's own hand-over");

        var reopened=new ScorebugCatalog(textureFile);
        var reopenedLayout=reopened.Layout;
        Check(reopenedLayout.Elements[0].BackgroundTexture?.ImagePath==pictureFile
            &&reopenedLayout.Elements[0].BackgroundTexture?.ImageStretch=="Tile"
            &&reopenedLayout.PartOff.Transition==LayoutTransition.SlideDown
            &&reopenedLayout.PartOn.Clip?.Name=="Part wipe",
            "imported textures and part motions survive a save and reopen");
    }
    finally
    {
        try{if(File.Exists(textureFile))File.Delete(textureFile);}catch{}
        try{if(File.Exists(pictureFile))File.Delete(pictureFile);}catch{}
    }
}

// ── Stage 7: venue control ────────────────────────────────────────────────────────────────────
// The protocol bytes are checked exactly, because a lighting node or a relay will not forgive a
// header that only looks right in the window.
var venueDevice = new VenueDevice { Name = "  ", Protocol = ControlProtocol.Sacn, Universe = 99999, Channel = 900, Note = 300, Port = 0 };
venueDevice.Normalize();
Check(venueDevice.Name.Length > 0 && venueDevice.Universe == 63999 && venueDevice.Channel == 512
    && venueDevice.Note == 127 && venueDevice.Port == 1,
    "a venue device repairs its name, universe, channel, note and port instead of sending out of range");

var oscPacket = ControlPackets.Osc("/cue/1", 0.75);
Check(oscPacket.Length == 16 && System.Text.Encoding.ASCII.GetString(oscPacket, 0, 6) == "/cue/1"
    && oscPacket[8] == (byte)',' && oscPacket[9] == (byte)'f'
    && Math.Abs(System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(oscPacket.AsSpan(12)) - 0.75f) < 0.0001,
    "an OSC send is a padded address, a float tag and a big-endian value");

var artPacket = ControlPackets.ArtDmx(7, [10, 20, 30], sequence: 4);
Check(System.Text.Encoding.ASCII.GetString(artPacket, 0, 8) == "Art-Net\0"
    && artPacket[12] == 4 && artPacket[15] == 7
    && artPacket[16] == 0 && artPacket[17] == 3
    && artPacket[18] == 10 && artPacket[20] == 30,
    "an Art-Net packet carries the universe, sequence and DMX slots");

var sacnPacket = ControlPackets.Sacn(3, [9, 8, 7], Guid.Empty, sequence: 2, priority: 120);
Check(sacnPacket.Length == 638 && sacnPacket[17] == 0x6E && sacnPacket[18] == 0
    && sacnPacket[111] == 2 && sacnPacket[108] == 120 && sacnPacket[113] == 0 && sacnPacket[114] == 3
    && sacnPacket[125] == 0 && sacnPacket[126] == 9 && sacnPacket[128] == 7 && sacnPacket[637] == 0,
    "an E1.31 packet is 638 bytes with its start code, universe, priority and 512 slots");

var notePacket = ControlPackets.MidiNote(60, 100);
var ccPacket = ControlPackets.MidiController(7, 50);
Check(notePacket.SequenceEqual(new byte[] { 0x90, 60, 100 }) && ccPacket.SequenceEqual(new byte[] { 0xB0, 7, 50 }),
    "a MIDI note and controller change use the channel-1 status bytes");

var enttec = ControlPackets.EnttecDmxUsbPro([1, 2, 3]);
Check(enttec.Length == 518 && enttec[0] == 0x7E && enttec[1] == 6 && enttec[2] == 1 && enttec[3] == 2
    && enttec[4] == 0 && enttec[5] == 1 && enttec[7] == 3 && enttec[^1] == 0xE7,
    "an Enttec DMX USB Pro frame has its header, 512 slots and footer");
var artPoll = ControlPackets.ArtPoll();
Check(artPoll.Length == 14 && System.Text.Encoding.ASCII.GetString(artPoll, 0, 8) == "Art-Net\0"
    && artPoll[8] == 0x00 && artPoll[9] == 0x20 && artPoll[11] == 14,
    "an ArtPoll asks every Art-Net node to identify itself");

var fadeCue = new LightingCue { FixtureId = "f1", Intensity = 1, FadeSeconds = 2, HoldSeconds = 3, Red = 200, Green = 100, Blue = 50, White = 25 };
var rgbw = new LightingFixture { StartChannel = 10, Channels = 4 };
Check(LightingMath.LevelAt(fadeCue, 0) == 0 && Math.Abs(LightingMath.LevelAt(fadeCue, 1) - 0.5) < 0.001
    && Math.Abs(LightingMath.LevelAt(fadeCue, 2) - 1) < 0.001 && LightingMath.LevelAt(fadeCue, 5) == 0,
    "a light cue fades up, holds and then goes out");
var universe = new byte[512];
DmxUniverse.Write(universe, rgbw, LightingMath.Channels(fadeCue, rgbw, 2));
Check(universe[9] == 200 && universe[10] == 100 && universe[11] == 50 && universe[12] == 25,
    "a four-channel cue lands on the fixture's own DMX slots");
var snapCue = new LightingCue { Intensity = 1, FadeSeconds = 0, Red = 255 };
Check(Math.Abs(LightingMath.LevelAt(snapCue, 0) - 1) < 0.001 && LightingMath.Channels(snapCue, rgbw, 0)[0] == 255,
    "a zero-fade cue is at full level on its first DMX frame");
var chaseCue = new LightingCue { Intensity = 1, FadeSeconds = 0.01, ChaseSeconds = 1 };
Check(Math.Abs(LightingMath.LevelAt(chaseCue, 0.26) - LightingMath.LevelAt(chaseCue, 0.51)) > 0.05,
    "a chase cycles the look instead of holding it steady");
var movingHead = new LightingFixture { StartChannel = 40, Profile = LightingProfile.MovingHead };
movingHead.Normalize();
var movingValues = LightingMath.Channels(new LightingCue { Intensity = 1, FadeSeconds = 0, Red = 255, Pan = 10, Tilt = 200 }, movingHead, 0);
Check(movingHead.Channels == 6 && movingValues.Length == 6 && movingValues[0] == 255
    && movingValues[4] == 10 && movingValues[5] == 200,
    "a moving-head profile writes dimmer, RGB, pan and tilt");
var dimmerFixture = new LightingFixture { Profile = LightingProfile.Dimmer };
dimmerFixture.Normalize();
Check(dimmerFixture.Channels == 1 && LightingMath.Channels(snapCue, dimmerFixture, 0).Length == 1,
    "a dimmer profile writes exactly one channel");
var multiCue = new LightingCue { FixtureId = "f1", FixtureIds = ["f1", "f2"] };
multiCue.Normalize();
Check(multiCue.Targets(new LightingFixture { Id = "f2" }) && !multiCue.Targets(new LightingFixture { Id = "f3" }),
    "a cue can target more than one fixture");

var mtc = new MtcDecoder();
TimeSpan? decoded = null;
for (var piece = 0; piece < 8; piece++)
{
    var value = piece switch
    {
        0 => 4, 1 => 0, 2 => 3, 3 => 0, 4 => 2, 5 => 0, 6 => 1, 7 => 2, _ => 0
    };
    decoded = mtc.Feed(0xF1, (piece << 4) | value, 0);
    if (piece < 7) Check(decoded is null, $"MTC quarter frame {piece + 1} waits for the rest of the frame");
}
Check(decoded is { } position && Math.Abs(position.TotalSeconds - (3600 + 123 + 4 / 25.0)) < 0.001 && mtc.Fps == 25,
    "eight MTC quarter frames decode to 01:02:03:04 at 25fps");

var clock = new TimecodeClock();
var started = DateTimeOffset.Now;
clock.SetFps(25);
clock.Update(TimeSpan.FromSeconds(10), started);
clock.Update(TimeSpan.FromSeconds(11), started.AddSeconds(2));
Check(Math.Abs(clock.Drift.TotalSeconds - (-1)) < 0.001 && clock.Running,
    "a slow timecode source shows one second of drift after two seconds");
clock.ReChase(TimeSpan.FromSeconds(11), started.AddSeconds(2));
Check(clock.Drift == TimeSpan.Zero && clock.PositionLabel == "00:00:11:00",
    "re-chase locks the clock to the source and clears the drift");
Check(LtcText.Parse("01:02:03:12") is { } ltc && ltc.Hours == 1 && ltc.Minutes == 2 && ltc.Seconds == 3,
    "an external LTC reader's HH:MM:SS:FF line is parsed");
Check(LtcText.Parse("not timecode") is null, "a foreign serial line is ignored instead of moving the clock");

// A timecode can also be the real time of day in a chosen zone instead of an incoming frame.
var wallZone = TimeZoneInfo.CreateCustomTimeZone("Test/Zone", TimeSpan.FromHours(10), "Test zone", "Test zone");
var wallNoon = new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero);
Check(WallClockTimecode.Position(wallZone, wallNoon, 0) == TimeSpan.FromHours(6),
    "a real-world timecode reads the chosen zone's own time of day");
Check(WallClockTimecode.Position(wallZone, wallNoon, -8 * 3600) == TimeSpan.FromHours(22),
    "a negative offset wraps at midnight instead of reading a negative hour");
var wallClock = new TimecodeClock();
wallClock.SetFps(25);
wallClock.ReChase(WallClockTimecode.Position(wallZone, wallNoon, 1), wallNoon);
Check(wallClock.PositionLabel == "06:00:01:00", "the plate reads HH:MM:SS:FF from the zone's clock");
var wallSettings = new TimecodeSettings { WallClock = true, TimeZoneId = TimeZoneInfo.Local.Id };
wallSettings.Normalize();
Check(wallSettings.WallClock && wallSettings.TimeZoneId == TimeZoneInfo.Local.Id,
    "a real-world timecode keeps the time zone it was set to");
wallSettings.TimeZoneId = "Nowhere/Mars";
wallSettings.Normalize();
Check(wallSettings.TimeZoneId.Length == 0,
    "a time zone this machine does not know is cleared instead of silently reading local time");

var emergencyState = new VenuePriorityState { Level = VenuePriority.Emergency, Label = "Evacuate", ExpiresAt = DateTimeOffset.Now.AddMinutes(1) };
var nowPriority = DateTimeOffset.Now;
Check(!VenueArbiter.Allows(emergencyState, VenuePriority.Cue, nowPriority, out _)
    && !VenueArbiter.Allows(emergencyState, VenuePriority.Takeover, nowPriority, out _)
    && VenueArbiter.Allows(emergencyState, VenuePriority.Emergency, nowPriority, out _),
    "an emergency cannot be intercepted by a cue, a schedule or a takeover");
var takeoverState = new VenuePriorityState { Level = VenuePriority.Takeover, Label = "Halftime" };
Check(!VenueArbiter.Allows(takeoverState, VenuePriority.Schedule, nowPriority, out var takeoverReason)
    && takeoverReason.Length > 0 && VenueArbiter.Allows(takeoverState, VenuePriority.Takeover, nowPriority, out _),
    "an operator takeover refuses schedule changes and says why");
var exclusiveState = new VenuePriorityState { ExclusiveUntil = nowPriority.AddSeconds(5) };
Check(!VenueArbiter.Allows(exclusiveState, VenuePriority.Cue, nowPriority, out _)
    && VenueArbiter.Allows(exclusiveState, VenuePriority.Takeover, nowPriority, out _),
    "an exclusive moment holds ordinary cues but not an operator takeover");
var expiredEmergency = new VenuePriorityState { Level = VenuePriority.Emergency, ExpiresAt = nowPriority.AddSeconds(-1) };
Check(VenueArbiter.Allows(expiredEmergency, VenuePriority.Schedule, nowPriority, out _),
    "an expired emergency releases the screens");

var stage7VenueFile = Path.Combine(Path.GetTempPath(), $"venue-{Guid.NewGuid():N}.json");
try
{
    var stage7Store = VenueStore.Load(stage7VenueFile);
    stage7Store.State.Devices.Add(new VenueDevice { Id = "d1", Name = "Lighting node", Protocol = ControlProtocol.ArtNet });
    stage7Store.State.Devices.Add(new VenueDevice { Id = "d1", Name = "Duplicate" });
    stage7Store.State.LightingCues.Add(new LightingCue { Id = "l1", Name = "Houselights down", FixtureId = "f1" });
    stage7Store.State.AudioCues.Add(new AudioSceneCue { Id = "a1", Name = "Walk-in", Action = AudioSceneAction.Play });
    stage7Store.State.Moments.Add(new VenueMoment { Id = "m1", Name = "Kickoff", LayoutId = "layout", LightingCueId = "l1", AudioCueId = "a1", DeviceIds = ["d1", "d1"], Exclusive = true });
    stage7Store.State.Zones.Add(new VenueZone { Id = "z1", Name = "Bowl", DisplayIds = ["display"] });
    stage7Store.State.Wayfinding.Add(new WayfindingBoard { Id = "w1", Name = "Gate board", Direction = "Gates 1–6" });
    stage7Store.Save();
    var reopenedVenue = VenueStore.Load(stage7VenueFile);
    Check(reopenedVenue.State.Devices.Count == 1 && reopenedVenue.State.Moments.Count == 1
        && reopenedVenue.State.Moments[0].DeviceIds.Count == 1 && reopenedVenue.State.Moments[0].Exclusive
        && reopenedVenue.State.Zones[0].DisplayIds.SequenceEqual(["display"])
        && reopenedVenue.State.AudioCues[0].Action == AudioSceneAction.Play,
        "devices, lighting, audio, moments, zones and wayfinding survive a venue save and reopen");
    Check(reopenedVenue.State.Integrations.Port == 8790 && reopenedVenue.State.Emergency.HoldSeconds == 0
        && reopenedVenue.State.Emergency.ChannelsOffline
        && reopenedVenue.State.Timecode.Fps == 25,
        "a venue written before Stage 7 gains working emergency, integration and timecode defaults");
}
finally { try { if (File.Exists(stage7VenueFile)) File.Delete(stage7VenueFile); } catch { } }

Check(VenueCommands.All.Any(command => command.Id == "emergency" && command.Destructive)
    && VenueCommands.All.Count(command => command.Destructive) == 4,
    "the local command list marks exactly the takeover and emergency commands destructive");

// A video hand-over made from a media clip is a show object: it carries the file, the mark in the
// take starts on, the beat the layout cuts in underneath and the chroma keys, and every live
// surface picks it by name from the same library.
var videoTransitionPath = Path.Combine(Path.GetTempPath(), $"video-transition-{Guid.NewGuid():N}.json");
try
{
    var videoCatalog = new ScorebugCatalog(videoTransitionPath);
    var madeVideo = videoCatalog.SaveVideoTransition(new VideoTransition
    {
        Name = "Wipe to clock", Path = @"C:\clips\wipe.mp4", MarkInSeconds = 1.5,
        CutSeconds = 0.75, LengthSeconds = 4.25,
        ChromaKeys = [new ChromaKeySpec { Color = "#00B140", Tolerance = 0.2 }]
    });
    var videoReopened = new ScorebugCatalog(videoTransitionPath);
    var storedVideo = videoReopened.FindVideoTransition(madeVideo.Id);
    Check(storedVideo is not null && videoReopened.VideoTransitions.Count == 1
        && Math.Abs(storedVideo.MarkInSeconds - 1.5) < 0.001 && Math.Abs(storedVideo.CutSeconds - 0.75) < 0.001
        && storedVideo.EffectiveKeys().Count == 1,
        "a video transition keeps its mark in, cut beat and chroma key across a save");

    var beforeVideoSignature = videoReopened.ContentSignature();
    videoReopened.SaveVideoTransition(new VideoTransition { Name = "Second wipe", Path = "second.mp4", MarkInSeconds = 2 });
    Check(videoReopened.ContentSignature() != beforeVideoSignature,
        "adding a video transition changes the content signature nodes are verified against");

    videoReopened.Update(layout => layout.TransitionVideoPath = @"C:\clips\default.mp4");
    var videoScene = new StoryboardScene
    {
        Name = "Take", LayoutId = videoReopened.Layout.Id, Transition = LayoutTransition.Fade, TransitionVideo = storedVideo!
    };
    var chosenVideo = storedVideo!;
    Check(videoReopened.PublishStoryboardScene(videoScene)
        && videoReopened.Layout.PublishedMotion?.VideoPath == chosenVideo.Path
        && Math.Abs((videoReopened.Layout.PublishedMotion?.VideoStartSeconds ?? 0) - 1.5) < 0.001
        && Math.Abs((videoReopened.Layout.PublishedMotion?.VideoCutSeconds ?? 0) - 0.75) < 0.001
        && videoReopened.Layout.PublishedMotion?.VideoChromaKeys.Count == 1
        && videoReopened.Layout.TransitionVideoPath == @"C:\clips\default.mp4",
        "taking a scene with a video hand-over applies its file, mark in, cut beat and keys to the take, not the layout");

    videoReopened.PublishStoryboardScene(new StoryboardScene
    {
        Name = "Plain cut", LayoutId = videoReopened.Layout.Id, ClearTransitionVideo = true
    });
    Check(videoReopened.Layout.PublishedMotion?.VideoPath.Length == 0
        && videoReopened.Layout.PublishedMotion?.VideoStartSeconds == 0
        && videoReopened.Layout.TransitionVideoPath == @"C:\clips\default.mp4",
        "choosing a plain transition clears the take's video and keeps the layout's own video");

    videoReopened.RemoveVideoTransition(madeVideo.Id);
    Check(videoReopened.VideoTransitions.All(video => video.Id != madeVideo.Id),
        "a video transition can be removed from the show's library");
}
finally { try { if (File.Exists(videoTransitionPath)) File.Delete(videoTransitionPath); } catch { } }

// A video animation is a video transition saved in the Animation Manager's own library. It carries
// the same clip, mark in, cut beat and keys, plus the choice to attach to one object or to a tag.
var videoAnimationPath = Path.Combine(Path.GetTempPath(), $"video-animation-{Guid.NewGuid():N}.json");
try
{
    var animationVideoCatalog = new ScorebugCatalog(videoAnimationPath);
    var animationTarget = new ScorebugElement
    {
        Name = "Score panel", Content = "{{HOME_SCORE}}", X = 40, Y = 40, Width = 220, Height = 90, FontSize = 48
    };
    animationVideoCatalog.Update(layout => layout.Elements.Add(animationTarget));
    var objectAnimation = animationVideoCatalog.SaveVideoAnimation(new VideoTransition
    {
        Name = "Fly into panel", Path = @"C:\clips\fly-panel.mp4", MarkInSeconds = 1.25,
        CutSeconds = 0.5, LengthSeconds = 3.5, Attachment = VideoAttachmentKind.Object,
        TargetLayoutId = animationVideoCatalog.Layout.Id, TargetElementId = animationTarget.Id,
        ChromaKeys = [new ChromaKeySpec { Color = "#00B140", Tolerance = 0.2 }]
    });
    var tagAnimation = animationVideoCatalog.SaveVideoAnimation(new VideoTransition
    {
        Name = "Fly on tag", Path = @"C:\clips\fly-tag.mp4", Attachment = VideoAttachmentKind.Tag, Tag = "LowerThird"
    });
    var reopenedAnimations = new ScorebugCatalog(videoAnimationPath);
    var storedObjectAnimation = reopenedAnimations.FindVideoAnimation(objectAnimation.Id);
    var storedTagAnimation = reopenedAnimations.FindVideoAnimation(tagAnimation.Id);
    Check(storedObjectAnimation is not null && reopenedAnimations.VideoAnimations.Count == 2
        && storedObjectAnimation.Attachment == VideoAttachmentKind.Object
        && storedObjectAnimation.TargetLayoutId == animationVideoCatalog.Layout.Id
        && storedObjectAnimation.TargetElementId == animationTarget.Id
        && Math.Abs(storedObjectAnimation.MarkInSeconds - 1.25) < 0.001
        && Math.Abs(storedObjectAnimation.CutSeconds - 0.5) < 0.001
        && storedObjectAnimation.EffectiveKeys().Count == 1
        && storedTagAnimation is not null && storedTagAnimation.Attachment == VideoAttachmentKind.Tag
        && storedTagAnimation.Tag == "LowerThird",
        "a video animation keeps its clip, object or tag attachment, mark in, cut beat and keys across a save");

    var beforeAnimationSignature = reopenedAnimations.ContentSignature();
    reopenedAnimations.SaveVideoAnimation(new VideoTransition { Name = "Second animation", Path = "second.mp4" });
    Check(reopenedAnimations.ContentSignature() != beforeAnimationSignature,
        "adding a video animation changes the content signature nodes are verified against");

    Check(reopenedAnimations.PublishStoryboardScene(new StoryboardScene
        {
            Name = "Fly panel in", LayoutId = reopenedAnimations.Layout.Id,
            Transition = LayoutTransition.Fade, TransitionVideo = storedObjectAnimation
        })
        && reopenedAnimations.Layout.PublishedMotion is { } animationMotion
        && animationMotion.VideoPath == storedObjectAnimation!.Path
        && animationMotion.VideoAttachment == VideoAttachmentKind.Object
        && animationMotion.VideoTargetLayoutId == animationVideoCatalog.Layout.Id
        && animationMotion.VideoTargetElementId == animationTarget.Id,
        "taking a scene with a video animation applies its attachment target to the take");

    var orphanObjectAnimation = new VideoTransition { Name = "Missing object", Path = "missing.mp4", Attachment = VideoAttachmentKind.Object };
    orphanObjectAnimation.Normalize();
    var orphanTagAnimation = new VideoTransition { Name = "Missing tag", Path = "missing.mp4", Attachment = VideoAttachmentKind.Tag };
    orphanTagAnimation.Normalize();
    Check(orphanObjectAnimation.Attachment == VideoAttachmentKind.FullFrame
        && orphanTagAnimation.Attachment == VideoAttachmentKind.FullFrame,
        "an object or tag video animation without a target falls back to the whole frame");

    reopenedAnimations.RemoveVideoAnimation(objectAnimation.Id);
    Check(reopenedAnimations.FindVideoAnimation(objectAnimation.Id) is null
        && reopenedAnimations.FindVideoAnimation(tagAnimation.Id) is not null,
        "a video animation can be removed from the animation library without touching the others");
}
finally { try { if (File.Exists(videoAnimationPath)) File.Delete(videoAnimationPath); } catch { } }

// The division record parentheses choice belongs to each record item; the default prints none.
var divisionRecordPath = Path.Combine(Path.GetTempPath(), $"division-record-{Guid.NewGuid():N}.json");
try
{
    var divisionCatalog = new ScorebugCatalog(divisionRecordPath);
    var recordItem = new ScorebugElement { Name = "Season record", Content = "{{HOME_RECORD}}", X = 60, Y = 60, Width = 320, Height = 70 };
    divisionCatalog.Update(layout => layout.Elements.Add(recordItem));
    Check(!recordItem.RecordIncludesDivision,
        "a record item prints no division record in parentheses by default");
    divisionCatalog.Update(layout =>
    {
        var target = layout.Elements.First(item => item.Id == recordItem.Id);
        target.RecordIncludesDivision = true;
    });
    var reopenedDivision = new ScorebugCatalog(divisionRecordPath);
    Check(reopenedDivision.Layout.Elements.First(item => item.Id == recordItem.Id).RecordIncludesDivision,
        "a record item keeps its division record parentheses choice across a save");
}
finally { try { if (File.Exists(divisionRecordPath)) File.Delete(divisionRecordPath); } catch { } }

// When only the division record is set, a record item prints 3-3 or (3-3) depending on its choice.
var divisionOnly = new GameEngine();
divisionOnly.NewGame("football");
divisionOnly.State.HomeRecord = "";
divisionOnly.State.HomeDivisionRecord = "3-3";
divisionOnly.State.AwayRecord = "";
divisionOnly.State.AwayDivisionRecord = "";
Check(ScoreboardTemplates.Bind("{{HOME_RECORD}}", divisionOnly.State) == "3-3"
    && ScoreboardTemplates.Bind("{{HOME_RECORD}}", divisionOnly.State, recordIncludesDivision: true) == "(3-3)",
    "a division-only record prints 3-3 or (3-3) for a record item");
Check(ScoreboardTemplates.Bind("{{HOME_DIVISION_RECORD}}", divisionOnly.State) == "3-3"
    && ScoreboardTemplates.Bind("{{HOME_DIVISION_RECORD}}", divisionOnly.State, recordIncludesDivision: true) == "(3-3)"
    && ScoreboardTemplates.Bind("{{AWAY_DIVISION_RECORD}}", divisionOnly.State, recordIncludesDivision: true) == "",
    "a division-record token prints bare or in parentheses, and an empty one prints nothing");

// The data-layer macro step turns off every matching layer on one layout or all layouts.
var dataLayersPath = Path.Combine(Path.GetTempPath(), $"data-layers-{Guid.NewGuid():N}.json");
try
{
    var dataLayers = new ScorebugCatalog(dataLayersPath);
    var firstLayout = dataLayers.Layout;
    var firstPlay = new ScorebugElement { Name = "Play clock layer", Content = "{{PLAY_CLOCK}}", X = 20, Y = 20, Width = 200, Height = 80 };
    var firstGame = new ScorebugElement { Name = "Game clock layer", Content = "{{GAME_CLOCK}}", X = 20, Y = 120, Width = 200, Height = 80 };
    dataLayers.Update(layout => { layout.Elements.Add(firstPlay); layout.Elements.Add(firstGame); });
    var secondIndex = dataLayers.AddLayout("Second", copyActive: true);
    var secondLayout = dataLayers.Displays[0].Layouts[secondIndex];
    var secondPlay = secondLayout.Elements.First(element => element.Name == "Play clock layer");
    var secondGame = secondLayout.Elements.First(element => element.Name == "Game clock layer");
    Check(dataLayers.SetDataLayersVisible(secondLayout.Id, "{{PLAY_CLOCK}}", false)
        && !secondPlay.Visible && firstPlay.Visible && secondGame.Visible,
        "a data-layer step turns off matching layers on one chosen layout only");
    Check(dataLayers.SetDataLayersVisible(null, "{{PLAY_CLOCK}}", true)
        && firstPlay.Visible && secondPlay.Visible,
        "a data-layer step can turn matching layers back on across every layout");
    Check(dataLayers.SetDataLayersVisible(null, "{{PLAY_CLOCK}}", false)
        && !firstPlay.Visible && !secondPlay.Visible && firstGame.Visible && secondGame.Visible,
        "a data-layer step turns off all layers showing one data field across every layout");
    Check(!dataLayers.SetDataLayersVisible(null, "{{NO_SUCH_FIELD}}", false),
        "a data-layer step skips when no layer shows the chosen data field");
    var guarded = new MacroAction
    {
        Kind = MacroActionKind.LayoutData, Path = "{{PLAY_CLOCK}}", Label = "Play clock",
        Home = false, OnlyIfLayoutId = firstLayout.Id
    };
    var guardedCopy = guarded.Copy();
    Check(guardedCopy.OnlyIfLayoutId == firstLayout.Id && guardedCopy.Summary.Contains("if on chosen layout", StringComparison.Ordinal),
        "a data-layer macro step keeps its layout guard through copy and summary");
}
finally { try { if (File.Exists(dataLayersPath)) File.Delete(dataLayersPath); } catch { } }

// One motion for each signed score change: +3 and +6 can play different animations.
var scoreAnimationPath = Path.Combine(Path.GetTempPath(), $"score-animation-{Guid.NewGuid():N}.json");
try
{
    var animationCatalog = new ScorebugCatalog(scoreAnimationPath);
    animationCatalog.ApplyScoreAnimationToLayout(3, MotionClip.AnimationPreset("Pulse"));
    var reopened = new ScorebugCatalog(scoreAnimationPath);
    Check(reopened.Layout.ScoreAnimationForAmount(3) is not null
        && reopened.Layout.ScoreAnimationForAmount(6) is null,
        "a +3 score animation is saved while +6 stays untouched");
    Check(reopened.Layout.ScoreAnimationForAmount(-3) is null,
        "a correction has its own entry instead of reusing the scoring animation");
    reopened.ApplyScoreAnimationToLayout(3, null);
    Check(reopened.Layout.ScoreAnimationForAmount(3) is null,
        "removing a score animation leaves that value with no motion");
}
finally { try { if (File.Exists(scoreAnimationPath)) File.Delete(scoreAnimationPath); } catch { } }

// A rule can ask whether a Live Switch object is on, and move a whole layer at once.
var objectLayout = new ScorebugLayout { Name = "Layers" };
var plate = new ScorebugElement { Name = "Plate", Visible = true, GroupId = "g1" };
var caption = new ScorebugElement { Name = "Caption", Visible = false, GroupId = "g1" };
var loose = new ScorebugElement { Name = "Loose note", Visible = true };
objectLayout.Elements.Add(plate);
objectLayout.Elements.Add(caption);
objectLayout.Elements.Add(loose);
var objectCondition = new AutomationCondition
{
    Field = AutomationField.ObjectVisible, Operator = AutomationOperator.IsTrue, Key = "g1"
};
Check(objectCondition.Matches(engine.State, objectLayout),
    "a layer counts as on while any of its objects is visible");
objectCondition.Key = "Plate";
Check(objectCondition.Matches(engine.State, objectLayout),
    "an object named by its own name reads the same as its id");
plate.Visible = false;
objectCondition.Key = "g1";
Check(!objectCondition.Matches(engine.State, objectLayout),
    "a layer with every object hidden reads as off");
Check(new AutomationCondition
        {
            Field = AutomationField.ObjectVisible, Operator = AutomationOperator.IsTrue, Key = "Loose note"
        }.Matches(engine.State, objectLayout),
    "a stand-alone object is offered to rules as well as layers");
Check(AutomationRules.Actions.Any(option => option.Kind == AutomationActionKind.MoveObjects
        && AutomationRules.Describe(new AutomationAction { Kind = AutomationActionKind.MoveObjects }).Contains("every object")),
    "the rule editor offers a move-objects action for a whole layer or the whole board");
Check(AutomationRules.IsStyleAction(AutomationActionKind.SetBold)
        && AutomationRules.IsStyleAction(AutomationActionKind.SetItalic)
        && AutomationRules.Actions.Any(option => option.Kind == AutomationActionKind.SetBold)
        && AutomationRules.Actions.Any(option => option.Kind == AutomationActionKind.SetItalic),
    "rules can turn text bold and italic and back again");
Check(AutomationRules.QuarterStyles.Any(option => option.Key == "Full" && option.Label == "Quarter 1")
        && AutomationRules.IsQuarterStyle("") && AutomationRules.IsQuarterStyle("Full") && !AutomationRules.IsQuarterStyle("nope")
        && AutomationRules.NormalizeQuarterStyle("Quarter 1") == "Full"
        && AutomationRules.Describe(new AutomationAction { Kind = AutomationActionKind.SetQuarterStyle, Value = "Full" }, "Quarter")
            == "Quarter quarter style → Quarter 1"
        && AutomationRules.Normalize([new AutomationRule { Actions = [new AutomationAction { Kind = AutomationActionKind.SetQuarterStyle, Value = "Quarter 1" }] }])
            .Single().Actions[0].Value == "Full",
    "a conditional can switch an element's quarter style between Quarter 1, Q1, 1Q, the number and 1st");
Check(AutomationRules.Normalize([new AutomationRule { Actions = [new AutomationAction { Kind = AutomationActionKind.Resize, Number = -5, Number2 = -5, Linked = true }] }])
        .Single().Actions[0].Copy().Linked
    && AutomationRules.Describe(new AutomationAction { Kind = AutomationActionKind.Resize, Number = -5, Number2 = -5, Linked = true }, "Score")
        == "Score resize → -5 × -5 · linked",
    "a resize action adds or subtracts from the size and can keep its proportions linked");

// A score motion and the default motion remember which layer they affect, and a state pair
// remembers which animation was chosen for it.
var featureCatalogPath = Path.Combine(Path.GetTempPath(), $"features-{Guid.NewGuid():N}.json");
try
{
    var featureCatalog = new ScorebugCatalog(featureCatalogPath);
    var aimedLayerId = featureCatalog.Layout.Elements.Count > 0 ? featureCatalog.Layout.Elements[0].Id : "layer";
    featureCatalog.ApplyScoreAnimationToLayout(3, MotionClip.AnimationPreset("Pulse"));
    featureCatalog.Update(layout => layout.SetScoreAnimationTarget(3, aimedLayerId));
    featureCatalog.Update(layout => layout.SetDefaultScoreAnimation(MotionClip.AnimationPreset("Pulse"), aimedLayerId));
    var featureReopened = new ScorebugCatalog(featureCatalogPath);
    Check(featureReopened.Layout.ScoreMotionTargetFor(3) == aimedLayerId,
        "a score motion remembers the layer it affects across a save");
    Check(featureReopened.Layout.ScoreMotionTargetFor(2) == aimedLayerId,
        "a value with no row of its own aims at the default motion's layer");
    var featureHomeScore = featureReopened.Layout.Elements.FirstOrDefault(element =>
        ScorebugLayout.PrintsScoreSide(element.Content, true)
        && !ScorebugLayout.PrintsScoreSide(element.Content, false));
    var featureAwayScore = featureReopened.Layout.Elements.FirstOrDefault(element =>
        ScorebugLayout.PrintsScoreSide(element.Content, false)
        && !ScorebugLayout.PrintsScoreSide(element.Content, true));
    Check(featureHomeScore is not null && featureAwayScore is not null,
        "the default layout has a home score layer and an away score layer to aim a motion at");
    if (featureHomeScore is not null && featureAwayScore is not null)
    {
        featureReopened.Update(layout =>
        {
            layout.SetScoreAnimationTarget(3, featureAwayScore.Id);
            layout.SetDefaultScoreAnimationTarget(featureAwayScore.Id);
        });
        Check(featureReopened.Layout.ScoreMotionTargetFor(3) == featureAwayScore.Id
            && featureReopened.Layout.ScoreMotionTargetFor(2) == featureAwayScore.Id,
            "a score motion aimed at the away score keeps that layer instead of moving to home");
    }
    featureReopened.Update(layout => layout.SetStateTransition(ScorebugLayout.MainStateId, "state-2", MotionClip.AnimationPreset("Pulse")));
    var pairReopened = new ScorebugCatalog(featureCatalogPath);
    Check(pairReopened.Layout.StateTransitionFor(ScorebugLayout.MainStateId, "state-2") is not null,
        "a state pair keeps the animation chosen for it across a save");
    pairReopened.Update(layout => layout.SetStateTransition(ScorebugLayout.MainStateId, "state-2", null));
    Check(pairReopened.Layout.StateTransitionFor(ScorebugLayout.MainStateId, "state-2") is null,
        "clearing a state pair falls back to the arriving state's own hand-over");
}
finally { try { if (File.Exists(featureCatalogPath)) File.Delete(featureCatalogPath); } catch { } }

// The Class detail (FR, SO, JR, SR or anything else) is a first-class player field: the graphic can
// print it, the snapshot carries it and a shared roster keeps it.
var classRoster = Roster.Create("Class test");
var classPlayer = classRoster.AddPlayer();
classPlayer.Name = "Jane Doe";
classPlayer.Position = "QB";
classPlayer.Class = "JR";
Check(PlayerFields.Fixed.Contains("Class") && PlayerFields.Read(classPlayer, "Class") == "JR",
    "the Class detail is a player field the graphic can print");
var classSelected = SelectedPlayer.From(classRoster, classPlayer);
Check(classSelected.Field("Class") == "JR" && classSelected.Class == "JR",
    "the selected player carries the class into the game snapshot");
var classFile = Path.Combine(Path.GetTempPath(), $"class-roster-{Guid.NewGuid():N}.spr");
try
{
    RosterFiles.SaveRoster(classFile, classRoster);
    var classLoaded = RosterFiles.LoadRoster(classFile);
    Check(classLoaded?.Players.FirstOrDefault()?.Class == "JR", "a shared roster keeps the class");
}
finally { try { if (File.Exists(classFile)) File.Delete(classFile); } catch { } }

// A macro can put a chosen player on air for one side, and its step reads clearly in the list.
var playerStep = new MacroAction { Kind = MacroActionKind.PlayerOnAir, Home = true, PlayerId = " p1 ", PlayerName = "Jane Doe" };
playerStep.Normalize();
var playerStepCopy = playerStep.Copy();
Check(playerStepCopy.Kind == MacroActionKind.PlayerOnAir && playerStepCopy.PlayerId == "p1"
    && playerStep.Summary.Contains("Jane Doe"),
    "a player-on-air macro step keeps its player and names them in the step list");

// ---------- Halftime clock show, capitalized flags and overrun custom timers ----------
{
    var clockEngine = new GameEngine();
    clockEngine.NewGame("football");
    clockEngine.SetClockMessage(GameClockMessage.Halftime);
    Check(clockEngine.State.GameClockText == "Halftime"
        && ScoreboardTemplates.Bind("{{GAME_CLOCK}}", clockEngine.State) == "Halftime",
        "the game clock can read Halftime");
    Check(ScoreboardTemplates.Bind("{{GAME_CLOCK}}", clockEngine.State, downCaps: true) == "HALFTIME",
        "Halftime is all caps when the element's all-caps setting is on");
    Check(ScoreboardTemplates.Bind("{{GAME_CLOCK}}", clockEngine.State, downCaps: false) == "Halftime",
        "Halftime keeps its case when the element's all-caps setting is off");
    clockEngine.SetClockMessage(GameClockMessage.Clock);
    Check(clockEngine.State.GameClockText == GameEngine.FormatClock(clockEngine.State.ClockSeconds),
        "the game clock returns from Halftime to the running time");
    Check(GameReport.Build(clockEngine.State) is { } clockReport && clockReport.Contains("Clock"),
        "the game report still builds with the Halftime option present");

    var flagNames = GameEngine.PenaltyTypes.Concat(GameEngine.PenaltyTypesFor("soccer"))
        .Concat(GameEngine.PenaltyTypesFor("basketball")).ToArray();
    Check(flagNames.Length > 0 && flagNames.All(name => GameEngine.TitleCasePenalty(name) == name)
        && GameEngine.PenaltyTypes.Contains("False Start") && GameEngine.PenaltyTypes.Contains("Pass Interference"),
        "every flag name is capitalized");
    Check(GameEngine.TitleCasePenalty("false start") == "False Start"
        && GameEngine.TitleCasePenalty("50-metre penalty") == "50-Metre Penalty",
        "a flag saved in sentence case is lifted to title case");
    Check(ScoreboardTemplates.Bind("{{PENALTY_TYPE}}", clockEngine.State) == string.Empty,
        "a flag type prints nothing while no flag is down");
    clockEngine.SetPenalty(true, "pass interference", true);
    Check(clockEngine.State.PenaltyType == "Pass Interference"
        && ScoreboardTemplates.Bind("{{PENALTY_TYPE}}", clockEngine.State) == "Pass Interference"
        && ScoreboardTemplates.Bind("{{PENALTY}}", clockEngine.State).EndsWith("Pass Interference", StringComparison.Ordinal),
        "a flag raised from an old sentence-case value prints capitalized");

    Check(ClockFormat.FormatSigned(65) == "01:05" && ClockFormat.FormatSigned(-65) == "-01:05",
        "a signed clock format prints the overrun past zero");
    Check(ClockFormat.TryParse("-1:05", out var signedSeconds) && signedSeconds == -65,
        "the operator can type a negative overrun time");
    var overrunEngine = new GameEngine();
    overrunEngine.NewGame("football");
    var overrunStat = overrunEngine.AddStat("Overrun", clock: true, countsUp: false, startSeconds: 1, overrun: true);
    Check(overrunStat.ClockOverrun && overrunStat.Display == "00:01",
        "a custom timer can be created with the overrun option");
    overrunEngine.ToggleStatClock(overrunStat.Id);
    Thread.Sleep(1100);
    overrunEngine.Tick();
    var afterExpiry = overrunEngine.State.Stats.First(s => s.Id == overrunStat.Id);
    Check(afterExpiry.ClockSeconds <= 0 && afterExpiry.ClockRunning,
        "an overrun timer keeps running when it reaches zero");
    Thread.Sleep(1100);
    overrunEngine.Tick();
    var pastZero = overrunEngine.State.Stats.First(s => s.Id == overrunStat.Id);
    Check(pastZero.ClockSeconds < 0 && pastZero.ClockRunning && pastZero.Display.StartsWith("-", StringComparison.Ordinal),
        "an overrun timer counts below zero and prints the overrun");
    var plainEngine = new GameEngine();
    plainEngine.NewGame("football");
    var plainStat = plainEngine.AddStat("Plain", clock: true, countsUp: false, startSeconds: 1);
    plainEngine.SetStatClock(plainStat.Id, 0);
    Check(!plainEngine.State.Stats.First(s => s.Id == plainStat.Id).ClockOverrun,
        "a timer without the overrun option still stops at zero");
}

// ---------- layout states keep their own hand-over, and layout A → B transitions work ----------
var stateCatalogPath = Path.Combine(Path.GetTempPath(), $"state-pair-{Guid.NewGuid():N}.json");
try
{
    var stateCatalog = new ScorebugCatalog(stateCatalogPath);
    var layoutId = stateCatalog.Layout.Id;
    stateCatalog.AddLayoutState(layoutId, "Clock only", out var stateId);
    stateCatalog.SetLayoutStateTransition(layoutId, stateId, LayoutTransition.SlideLeft, 1.25,
        MotionClip.TransitionPreset("Wipe left"));
    // An artwork edit while the state is selected autosaves the look; it must not reset the
    // state's own transition back to the layout's hand-over.
    stateCatalog.Update(layout => layout.Name = "Main layout");
    var updated = stateCatalog.UpdateLayoutState(layoutId, stateId);
    var stateAfter = stateCatalog.Layout.StateFor(stateId)!;
    Check(updated && stateAfter.Transition == LayoutTransition.SlideLeft
        && Math.Abs(stateAfter.Seconds - 1.25) < 0.001 && stateAfter.TransitionClip?.Name == "Wipe left",
        "autosaving a state keeps that state's own hand-over");
    var stateReopened = new ScorebugCatalog(stateCatalogPath);
    var persistedState = stateReopened.Layout.StateFor(stateId)!;
    Check(persistedState.Transition == LayoutTransition.SlideLeft && Math.Abs(persistedState.Seconds - 1.25) < 0.001
        && persistedState.TransitionClip?.Name == "Wipe left",
        "each layout state saves its own hand-over across a reload");

    var second = stateCatalog.AddLayout("Second layout");
    var firstLayout = stateCatalog.ActiveDisplay.Layouts[0];
    var secondLayout = stateCatalog.ActiveDisplay.Layouts[1];
    stateCatalog.PublishLayout(stateCatalog.ActiveDisplay.Id, 0);
    stateCatalog.SaveLayoutTransition(new LayoutTransitionRule
    {
        FromLayoutId = firstLayout.Id, ToLayoutId = secondLayout.Id,
        Transition = LayoutTransition.SlideLeft, Seconds = 1.4
    });
    stateCatalog.PublishLayout(stateCatalog.ActiveDisplay.Id, 1);
    Check(secondLayout.PublishedMotion is { } pairMotion && pairMotion.Transition == LayoutTransition.SlideLeft
        && Math.Abs(pairMotion.Seconds - 1.4) < 0.001,
        "a layout A to B transition from the manager plays when B goes on air");
    Check(secondLayout.Transition != LayoutTransition.SlideLeft || secondLayout.TransitionSeconds != 1.4,
        "a pair transition does not overwrite the layout's own transition design");
    var pairReopened = new ScorebugCatalog(stateCatalogPath);
    var savedPair = pairReopened.FindLayoutTransition(firstLayout.Id, secondLayout.Id);
    Check(savedPair is not null && savedPair.Transition == LayoutTransition.SlideLeft
        && Math.Abs(savedPair.Seconds - 1.4) < 0.001,
        "a layout A to B transition saves with the show");
    Check(pairReopened.RemoveLayoutTransition(firstLayout.Id, secondLayout.Id)
        && pairReopened.FindLayoutTransition(firstLayout.Id, secondLayout.Id) is null,
        "a layout A to B transition can be removed");
    _ = second;
}
finally { try { if (File.Exists(stateCatalogPath)) File.Delete(stateCatalogPath); } catch { } }

// A ready-made score motion keeps a stable id, so the rule picker always finds the same clip.
var popPreset = MotionClip.ScoreAnimationPreset("Pop");
var popAgain = MotionClip.ScoreAnimationPreset("Pop");
Check(popPreset.Id == popAgain.Id && popPreset.Id == "score-preset-pop"
    && MotionClip.ScoreAnimationPreset("Fade").Id != popPreset.Id,
    "a ready-made score motion keeps one stable identity");
Check(MotionClip.ScoreAnimationPresets.Contains("Shrink wheel") && MotionClip.ScoreAnimationPresets.Contains("Spin")
    && MotionClip.ScoreAnimationPresets.Contains("Flip") && MotionClip.ScoreAnimationPresets.Contains("Spin flip"),
    "score animation choices include Shrink wheel, Spin, Flip and Spin flip");
var spinFlipPreset = MotionClip.ScoreAnimationPreset("Spin flip");
var spinFlipPhase = spinFlipPreset.Phases[0];
var spinFlipTrack = spinFlipPhase.Tracks.FirstOrDefault(track => track.Target == MotionTarget.ScaleX);
Check(spinFlipPreset.Id == "score-preset-spin-flip" && !spinFlipPreset.Loop
    && spinFlipTrack is not null && spinFlipTrack.Keys.Any(key => key.Value <= -0.99)
    && spinFlipPhase.Tracks.All(track => track.Target is not (MotionTarget.Rotate or MotionTarget.ScaleY))
    && spinFlipPhase.Tracks.All(track => Math.Abs(track.End - spinFlipPhase.Seconds) < 0.002)
    && MotionClip.AnimationPreset("Spin flip").Phases[0].Tracks.Any(track => track.Target == MotionTarget.ScaleX),
    "Spin flip matches Jump + flip (a full vertical flip on ScaleX) and spans its whole length");
Check(MotionClip.AnimationPresets.Contains("Shrink wheel") && MotionClip.AnimationPresets.Contains("Flip")
    && MotionClip.AnimationPresets.Contains("Spin flip")
    && !MotionClip.AnimationPreset("Spin flip").Loop,
    "the Animation Maker style list includes Shrink wheel, Flip and Spin flip");
Check(Enum.IsDefined(ElementLogicAction.Shake), "element logic has a shake action");

// ---------- Work Together: multi-machine collaboration ----------
var collabSettings = new CollaborationSettings
{
    Peers = " 100.64.0.12:8792\nhttp://ribbon.ts.net:8792/\n# comment\nhttps://desk.example/collab, http://100.64.0.12:8792 ",
    Token = " secret ", Port = 90000, MachineName = " Desk A "
};
collabSettings.Normalize();
var collabPeers = collabSettings.PeerUrls();
Check(collabPeers.SequenceEqual(["http://100.64.0.12:8792", "http://ribbon.ts.net:8792", "https://desk.example/collab"])
    && collabSettings.Port == 65535 && collabSettings.MachineName == "Desk A"
    && collabSettings.Token == "secret" && collabSettings.MachineId.Length > 0,
    "Work Together settings normalize peer URLs, port, token and machine id");
Check(collabSettings.Copy().MachineId == collabSettings.MachineId
    && CollaborationSections.All.Length == 11
    && CollaborationSections.All.Contains(CollaborationSections.Preview)
    && CollaborationSections.All.Contains(CollaborationSections.Review)
    && CollaborationSections.All.Contains(CollaborationSections.Replay)
    && CollaborationSections.All.Contains(CollaborationSections.Playback)
    && CollaborationSections.All.Contains(CollaborationSections.Files)
    && CollaborationSections.All.Contains(CollaborationSections.Windows)
    && CollaborationSections.All.All(section => collabSettings.Shares(section))
    && !collabSettings.Shares("unknown"),
    "Work Together keeps one machine id and shares every part of the show, including previews, review, replays, playback, files and window state");
var tickJsonOptions = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
var tickEngine = new GameEngine(); tickEngine.NewGame("basketball");
var tickBeforeState = tickEngine.CloneState();
var tickAfterState = tickEngine.CloneState();
tickBeforeState.Stats = [new GameStat("timer", "Timer", IsClock: true, ClockSeconds: 60, ClockRunning: true)];
tickAfterState.Stats = [new GameStat("timer", "Timer", IsClock: true, ClockSeconds: 59, ClockRunning: true)];
tickBeforeState.ClockRunning = true; tickAfterState.ClockRunning = true;
tickBeforeState.ClockSeconds = 720; tickAfterState.ClockSeconds = 719;
var tickBeforeJson = JsonSerializer.Serialize(tickBeforeState, tickJsonOptions);
var tickAfterJson = JsonSerializer.Serialize(tickAfterState, tickJsonOptions);
Check(CollaborationRules.GameTickOnly(tickBeforeJson, tickAfterJson),
    "Work Together recognises a running clock tick as tick-only");
var scoreChanged = tickEngine.CloneState(); scoreChanged.HomeScore = tickAfterState.HomeScore + 1;
var stopChanged = tickEngine.CloneState(); stopChanged.ClockRunning = false;
Check(!CollaborationRules.GameTickOnly(tickAfterJson, JsonSerializer.Serialize(scoreChanged, tickJsonOptions))
    && !CollaborationRules.GameTickOnly(tickAfterJson, JsonSerializer.Serialize(stopChanged, tickJsonOptions)),
    "Work Together treats score and clock start/stop edits as new versions");
Check(CollaborationRules.IncomingWins(3, "a", 2, "z")
    && !CollaborationRules.IncomingWins(2, "z", 3, "a")
    && CollaborationRules.IncomingWins(2, "b", 2, "a")
    && !CollaborationRules.IncomingWins(2, "a", 2, "b"),
    "a newer shared section wins and an equal version has a stable tie-break");

CollaborationSection MakeShared(string name, long version, string origin, string data)
{
    var section = new CollaborationSection { Name = name, Version = version, Origin = origin, Data = data };
    section.Normalize();
    section.Hash = CollaborationRules.Digest(data);
    return section;
}
void MergeShared(CollaborationSection local, CollaborationSection incoming)
{
    if (CollaborationRules.ApplyIncoming(local, incoming, out var applied) && !applied)
        throw new Exception("FAIL: Work Together applied an older section");
}

var machineAGame = MakeShared(CollaborationSections.Game, 1, "A", "{\"score\":1}");
var machineADesign = MakeShared(CollaborationSections.Design, 0, "A", "old");
var machineBGame = MakeShared(CollaborationSections.Game, 0, "B", "old");
var machineBDesign = MakeShared(CollaborationSections.Design, 1, "B", "new");
MergeShared(machineAGame, machineBGame);
MergeShared(machineADesign, machineBDesign);
MergeShared(machineBGame, machineAGame);
MergeShared(machineBDesign, machineADesign);
Check(machineAGame.Version == 1 && machineAGame.Data == "{\"score\":1}"
    && machineBGame.Version == 1 && machineBGame.Data == "{\"score\":1}"
    && machineADesign.Version == 1 && machineADesign.Data == "new"
    && machineBDesign.Version == 1 && machineADesign.Data == "new",
    "two machines editing different parts end with both edits on both machines");

var concurrentA = MakeShared(CollaborationSections.Game, 2, "A", "from A");
var concurrentB = MakeShared(CollaborationSections.Game, 2, "B", "from B");
MergeShared(concurrentA, concurrentB);
MergeShared(concurrentB, concurrentA);
Check(concurrentA.Data == concurrentB.Data && concurrentA.Data == "from B",
    "two machines editing the same part at the same logical time pick the same winner");
var offlinePeer = MakeShared(CollaborationSections.Design, 0, "C", "stale");
MergeShared(offlinePeer, machineADesign);
Check(offlinePeer.Data == "new" && offlinePeer.Version == 1,
    "a machine that missed an edit catches up when it joins the group again");
Check(CollaborationRules.Digest("same") == CollaborationRules.Digest("same")
    && CollaborationRules.Digest("one") != CollaborationRules.Digest("two"),
    "Work Together hashes sections so unchanged parts are not applied again");

// ---------- Stage 2: frame-anchored telestration ----------
var annotationDoc = AnnotationDocument.Create("replay.mp4");
var sharedSet = annotationDoc.ActiveSet!;
sharedSet.Name = "Shared look";
annotationDoc.SetFieldLine(2, new AnnotationFieldLine
{
    Kind = "LineOfScrimmage", Start = new AnnotationPoint(0.1, 0.4), End = new AnnotationPoint(0.9, 0.45)
});
var firstNumber = annotationDoc.AddMark(new AnnotationMark
{
    Tool = AnnotationTool.Number, Frame = 120, Points = [new AnnotationPoint(0.2, 0.3)]
}, sharedSet.Id);
var secondNumber = annotationDoc.AddMark(new AnnotationMark
{
    Tool = AnnotationTool.Number, Frame = 120, Points = [new AnnotationPoint(0.6, 0.3)]
}, sharedSet.Id);
Check(firstNumber.Number == 1 && secondNumber.Number == 2,
    "sequence numbers count up on the frame");
var spotlight = annotationDoc.AddMark(new AnnotationMark
{
    Tool = AnnotationTool.Spotlight, Frame = 240, Color = "#FFFF0000", Width = 6,
    Points = [new AnnotationPoint(0.1, 0.2), new AnnotationPoint(0.9, 0.8)], Presenter = "Analyst"
}, sharedSet.Id);
var cameraSet = annotationDoc.AddSet("End zone", 2, sharedAcrossAngles: false);
var cameraMark = annotationDoc.AddMark(new AnnotationMark
{
    Tool = AnnotationTool.Label, Frame = 120, Text = "Ball", Points = [new AnnotationPoint(0.5, 0.5), new AnnotationPoint(0.7, 0.4)]
}, cameraSet.Id, 2);
Check(annotationDoc.MarksAt(120, 2, sharedSet.Id).Count() == 2
    && annotationDoc.MarksAt(120, 2, cameraSet.Id).Single().Text == "Ball"
    && annotationDoc.MarksAt(120, 1, cameraSet.Id).Count() == 0
    && annotationDoc.MarksAt(121, 2, sharedSet.Id).Count() == 0,
    "marks stay on their frame and a per-angle set stays on its angle");
Check(annotationDoc.FieldLinesFor(2).Single().Kind == "LineOfScrimmage"
    && annotationDoc.SetFor(2).Id == cameraSet.Id && annotationDoc.SetFor(3).Id == sharedSet.Id,
    "the desk remembers field marks and the last set per camera");
var duplicateSet = annotationDoc.DuplicateSet(sharedSet.Id, "Copy look");
Check(duplicateSet is not null && duplicateSet.Marks.Count == sharedSet.Marks.Count
    && duplicateSet.Id != sharedSet.Id && annotationDoc.MoveSet(duplicateSet.Id, -1)
    && annotationDoc.MarksAt(240, 2, sharedSet.Id).Single().Presenter == "Analyst",
    "annotation sets duplicate, reorder and keep presenter names");
var annotationPath = Path.Combine(Path.GetTempPath(), $"annotations-{Guid.NewGuid():N}.annotations.json");
try
{
    Check(AnnotationStore.PathForClip("C:/clips/goal.mp4").EndsWith("goal.mp4.annotations.json", StringComparison.Ordinal)
        && AnnotationStore.Save(annotationDoc, annotationPath)
        && AnnotationStore.Save(annotationDoc, annotationPath),
        "an annotation document saves beside its clip with a schema version");
    var loadedDoc = AnnotationStore.Load(annotationPath);
    Check(loadedDoc is not null && loadedDoc.SchemaVersion == AnnotationDocument.CurrentSchemaVersion
        && loadedDoc.Sets.Count == annotationDoc.Sets.Count
        && loadedDoc.MarksAt(120, 2, sharedSet.Id).Any(mark => mark.Id == firstNumber.Id)
        && loadedDoc.MarksAt(240, 2, sharedSet.Id).Single().Tool == AnnotationTool.Spotlight
        && Math.Abs(loadedDoc.FieldLinesFor(2).Single().End.Y - 0.45) < 0.0001,
        "annotation vectors, sets, fields and frames round-trip through the store");
    File.WriteAllText(annotationPath, "{ damaged");
    var recoveredDoc = AnnotationStore.Load(annotationPath);
    Check(recoveredDoc is not null && recoveredDoc.MarksAt(240, 2, sharedSet.Id).Count() == 1,
        "a damaged annotation file falls back to its last good backup");
}
finally
{
    try { File.Delete(annotationPath); } catch { }
    try { File.Delete(annotationPath + ".bak"); } catch { }
    try { File.Delete(annotationPath + ".tmp"); } catch { }
}
var migratedAnnotations = AnnotationStore.MigrateLegacy("{\"strokes\":[{\"color\":\"#FF00FF00\",\"width\":4,\"points\":[{\"x\":0.1,\"y\":0.2},{\"x\":0.5,\"y\":0.6}]}],\"zones\":[{\"kind\":\"Spot\",\"color\":\"#FFFF0000\",\"width\":2,\"start\":{\"x\":0.3,\"y\":0.4},\"end\":{\"x\":0.6,\"y\":0.7}}]}");
Check(migratedAnnotations.SchemaVersion == AnnotationDocument.CurrentSchemaVersion
    && migratedAnnotations.Sets.Count == 1 && migratedAnnotations.Sets[0].SharedAcrossAngles
    && migratedAnnotations.Sets[0].Marks.Count == 2
    && migratedAnnotations.Sets[0].Marks[0].Tool == AnnotationTool.Pen
    && migratedAnnotations.Sets[0].Marks[1].Tool == AnnotationTool.Spot
    && migratedAnnotations.Sets[0].Marks.All(mark => mark.Frame == 0)
    && Math.Abs(migratedAnnotations.Sets[0].Marks[0].Points[1].Y - 0.6) < 0.0001,
    "b1.3 live strokes and zones migrate into one shared frame-anchored set");

var adLogPath = Path.Combine(Path.GetTempPath(), $"scoreplus-adlog-{Guid.NewGuid():N}.json");
var adExportPath = Path.Combine(Path.GetTempPath(), $"scoreplus-adlog-{Guid.NewGuid():N}.spal");
try
{
    AdLogStore.UsePath(adLogPath);
    AdLogStore.Reset();
    var cutRun = AdLogStore.BeginRun(@"C:\ads\spot.mp4", "Spot", 30);
    AdLogStore.FinishRun(@"C:\ads\spot.mp4", cutRun!.Value, 12, completed: false);
    var fullRun = AdLogStore.BeginRun(@"C:\ads\spot.mp4", "Spot", 30);
    AdLogStore.FinishRun(@"C:\ads\spot.mp4", fullRun!.Value, 30, completed: true);
    var spot = AdLogStore.All().Single(clip => clip.Name == "Spot");
    Check(spot.Plays == 2 && spot.Runs.Count == 2 && spot.CutShortRuns == 1 && spot.FullRuns == 1,
        "the advertisement log records every play run as full or cut short");
    Check(AdLogStore.ExportSpal(adExportPath, out var adExportError) && File.Exists(adExportPath)
        && File.ReadAllText(adExportPath).Contains("ScorePlus Advertisement Log")
        && File.ReadAllText(adExportPath).Contains("Cut short") == false
        && File.ReadAllText(adExportPath).Contains("spot.mp4"),
        "the advertisement log exports its clips and runs as a .spal file");
}
finally
{
    AdLogStore.UsePath(null);
    try { File.Delete(adLogPath); } catch { }
    try { File.Delete(adExportPath); } catch { }
}

{
    var profiles = SwitcherProfiles.All;
    Check(profiles.Any(profile => profile.Vendor == SwitcherVendor.BlackmagicDesign && profile.Controls.Any(control => control.Kind == SwitcherControlKind.Fader))
        && profiles.Any(profile => profile.Vendor == SwitcherVendor.GrassValley && profile.Controls.Any(control => control.Kind == SwitcherControlKind.Button) && profile.Controls.Any(control => control.Kind == SwitcherControlKind.Fader)),
        "production switcher profiles include Blackmagic Design and Grass Valley with buttons and faders");
    var switcherDoc = SwitcherConsoleStore.Default();
    var switcherRouter = new SwitcherConsoleRouter();
    var pad = switcherDoc.Bindings.First(binding => binding.Command == SwitcherCommandKind.PreviewCamera);
    var padPress = switcherRouter.Process(switcherDoc, pad.ControlId, 1);
    var padHold = switcherRouter.Process(switcherDoc, pad.ControlId, 1);
    Check(padPress.Count == 1 && padPress[0].Command == SwitcherCommandKind.PreviewCamera && padHold.Count == 0,
        "a switcher button fires once on the press edge");
    var padRelease = switcherRouter.Process(switcherDoc, pad.ControlId, 0);
    var padAgain = switcherRouter.Process(switcherDoc, pad.ControlId, 1);
    Check(padRelease.Count == 0 && padAgain.Count == 1, "a switcher button re-arms after release");
    var bypassDoc = new SwitcherConsoleDocument
    {
        ActiveProfileId = SwitcherProfiles.Default.Id,
        Bindings = [ new SwitcherBinding { ControlId = "midi:note:60", Command = SwitcherCommandKind.PreviewCamera, Target = "2", BypassPreview = true } ]
    };
    bypassDoc.Normalize();
    var cut = new SwitcherConsoleRouter().Process(bypassDoc, "midi:note:60", 1);
    Check(cut.Count == 1 && cut[0].Command == SwitcherCommandKind.CutCamera && cut[0].BypassPreview && cut[0].Target == "2",
        "bypass preview turns a preview binding into a direct cut");
    var faderControl = SwitcherProfiles.Default.Controls.First(control => control.Kind == SwitcherControlKind.Fader);
    var faderDoc = new SwitcherConsoleDocument
    {
        ActiveProfileId = SwitcherProfiles.Default.Id,
        Bindings = [ new SwitcherBinding { ControlId = faderControl.Id, Command = SwitcherCommandKind.TakeLayout } ]
    };
    faderDoc.Normalize();
    var faderRouter = new SwitcherConsoleRouter();
    var faderLow = faderRouter.Process(faderDoc, faderControl.Id, 0.2);
    var faderHigh = faderRouter.Process(faderDoc, faderControl.Id, 0.6);
    var faderMore = faderRouter.Process(faderDoc, faderControl.Id, 1.0);
    var faderBack = faderRouter.Process(faderDoc, faderControl.Id, 0.1);
    var faderAgain = faderRouter.Process(faderDoc, faderControl.Id, 0.7);
    Check(faderLow.Count == 0 && faderHigh.Count == 1 && faderMore.Count == 0 && faderBack.Count == 0 && faderAgain.Count == 1,
        "a T-bar fader fires once per pass across halfway");
    Check(SwitcherMidi.TryMap(0x90, 60, 100, out var midiId, out var midiValue) && midiId == "midi:note:60" && midiValue > 0.5
        && SwitcherMidi.TryMap(0xB0, 7, 0, out var ccId, out var ccValue) && ccId == "midi:cc:7" && ccValue == 0
        && !SwitcherMidi.TryMap(0xF8, 0, 0, out _, out _),
        "MIDI notes and controllers map to switcher control ids");
    Check(SwitcherLineProtocol.TryParse("BUTTON cam1 1", out var lineId, out var lineValue) && lineId == "cam1" && lineValue == 1
        && SwitcherLineProtocol.TryParse("FADER tbar 0.5", out var faderId, out var faderValue) && faderId == "tbar" && Math.Abs(faderValue - 0.5) < 0.001
        && !SwitcherLineProtocol.TryParse("# comment", out _, out _),
        "the switcher line protocol reads buttons and faders");
    var roundDoc = SwitcherConsoleStore.Deserialize(SwitcherConsoleStore.Serialize(switcherDoc));
    Check(roundDoc is not null && roundDoc.ActiveProfileId == switcherDoc.ActiveProfileId && roundDoc.Bindings.Count == switcherDoc.Bindings.Count,
        "a switcher document round-trips through JSON");
    Check(SwitcherProfiles.All.Any(profile => profile.Name.Contains("ATEM Mini Extreme", StringComparison.OrdinalIgnoreCase))
        && SwitcherProfiles.All.Any(profile => profile.Name.Contains("Stream Deck", StringComparison.OrdinalIgnoreCase))
        && SwitcherProfiles.All.Any(profile => profile.Name.Contains("X-Touch", StringComparison.OrdinalIgnoreCase))
        && SwitcherProfiles.All.Any(profile => profile.Name.Contains("Korg", StringComparison.OrdinalIgnoreCase)),
        "switcher profiles include more Blackmagic, Stream Deck, X-Touch and Korg panels");
    Check(Enum.TryParse<SwitcherCommandKind>("TalkbackToggle", out _) && Enum.TryParse<SwitcherCommandKind>("FireLightCue", out _)
        && Enum.TryParse<SwitcherCommandKind>("VenueTakeover", out _) && Enum.TryParse<SwitcherCommandKind>("FireMoment", out _)
        && Enum.TryParse<SwitcherCommandKind>("OpenWindow", out _) && Enum.TryParse<SwitcherCommandKind>("PlayClip", out _),
        "switcher commands cover talkback, lighting, venue takeover, moments, windows and clips");
    var led = new SwitcherBinding { ControlId = "pad1", Command = SwitcherCommandKind.RunMacro, Target = "TD", LedLabel = "   TOUCHDOWN   123456789012345678901234567890  " };
    led.Normalize();
    Check(led.LedLabel.Length == 24 && led.LedLabel.StartsWith("TOUCHDOWN", StringComparison.Ordinal),
        "a switcher binding keeps a trimmed, short LED label");
    var ledDoc = SwitcherConsoleStore.Deserialize(SwitcherConsoleStore.Serialize(new SwitcherConsoleDocument
    {
        ActiveProfileId = SwitcherProfiles.Default.Id, Bindings = [led]
    }));
    Check(ledDoc is not null && ledDoc.Bindings.Single().LedLabel == led.LedLabel,
        "the LED label saves and reloads with the switcher document");
    Check(new ScorebugLayout().MasterFullFrame, "a layout turns full-screen MASTER A/B on by default");
    Check(ScorebugDisplay.FullFrameMasterIndex(true, [1, 2]) == 1
        && ScorebugDisplay.FullFrameMasterIndex(true, [2, 1]) == 0
        && ScorebugDisplay.FullFrameMasterIndex(true, [0, 3]) == 1
        && ScorebugDisplay.FullFrameMasterIndex(true, [0, 0]) == -1
        && ScorebugDisplay.FullFrameMasterIndex(false, [1, 2]) == -1,
        "a full-screen layout keeps only the newest master on video and keeps both off when turned off");
    var masterPath = Path.Combine(Path.GetTempPath(), $"sp-master-{Guid.NewGuid():N}.json");
    var masterSpl = Path.Combine(Path.GetTempPath(), $"sp-master-{Guid.NewGuid():N}.spl");
    var masterSpd = Path.Combine(Path.GetTempPath(), $"sp-master-{Guid.NewGuid():N}.spd");
    var masterCopyPath = Path.Combine(Path.GetTempPath(), $"sp-master-copy-{Guid.NewGuid():N}.json");
    try
    {
        var masterCatalog = new ScorebugCatalog(masterPath);
        Check(masterCatalog.SetMasterFullFrame(masterCatalog.Layout.Id, false)
            && !new ScorebugCatalog(masterPath).Layout.MasterFullFrame,
            "the full-screen MASTER A/B setting belongs to a layout and saves with the show");
        ScorebugFiles.SaveLayout(masterSpl, masterCatalog.Layout);
        Check(ScorebugFiles.LoadLayout(masterSpl) is { MasterFullFrame: false },
            "a layout keeps its full-screen MASTER A/B setting in an .spl file");
        ScorebugFiles.SaveDisplay(masterSpd, masterCatalog.ActiveDisplay);
        Check(ScorebugFiles.LoadDisplay(masterSpd) is { Layouts.Count: > 0 } savedMasterDisplay
            && !savedMasterDisplay.Layouts[0].MasterFullFrame,
            "a display layout keeps its full-screen MASTER A/B setting in an .spd file");
        var masterDocument = masterCatalog.ExportDocument();
        var masterCopy = new ScorebugCatalog(masterCopyPath);
        masterCopy.ApplyDocument(masterDocument);
        Check(!masterCopy.Layout.MasterFullFrame
            && !masterCatalog.Layout.Copy("Copy").MasterFullFrame,
            "the layout's full-screen MASTER A/B setting travels in the Work Together design document and copies with the layout");
    }
    finally
    {
        foreach (var path in new[] { masterPath, masterSpl, masterSpd, masterCopyPath })
            try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
    var textTile = new MultiviewLayoutTile { Text = "Hello", TextColor = "#FFCC00", TextSize = 42, TextBold = true, TextBackground = "#112233", TextFont = "Segoe UI", TextBottom = true, TextTimecode = true, TextTimecodeFormat = "Minutes", ShowTimecode = true };
    Check(textTile.Text == "Hello" && textTile.TextColor == "#FFCC00" && textTile.TextSize == 42 && textTile.TextBold
        && textTile.TextBackground == "#112233" && textTile.TextFont == "Segoe UI" && textTile.TextBottom
        && textTile.TextTimecode && textTile.TextTimecodeFormat == "Minutes" && textTile.ShowTimecode,
        "a Multiview layout tile carries custom text settings, background, font, bottom banner and timecode settings");
    var fixedMoment = new DateTime(2026, 12, 24, 12, 34, 56, 345);
    var midnightMoment = new DateTime(2026, 12, 24, 0, 5, 9, 5);
    Check(ScoreboardTemplates.TimecodeAt(fixedMoment, null) == "12:34:56:34"
        && ScoreboardTemplates.TimecodeAt(fixedMoment, "Seconds") == "12:34:56"
        && ScoreboardTemplates.TimecodeAt(fixedMoment, "Minutes") == "12:34"
        && ScoreboardTemplates.TimecodeAt(fixedMoment, "TwelveSeconds") == "12:34:56 PM"
        && ScoreboardTemplates.TimecodeAt(fixedMoment, "TwelveMinutes") == "12:34 PM"
        && ScoreboardTemplates.TimecodeAt(fixedMoment, "Twelve") == "12:34:56:34 PM"
        && ScoreboardTemplates.TimecodeAt(midnightMoment, null) == "00:05:09:00"
        && ScoreboardTemplates.TimecodeAt(midnightMoment, "Twelve") == "12:05:09:00 AM"
        && ScoreboardTemplates.NormalizeTimecodeFormat(" twelveSeconds ") == "TwelveSeconds"
        && ScoreboardTemplates.NormalizeTimecodeFormat("bogus") == "",
        "timecode formats any exact moment for Multiview text tiles and replay fill tiles, with normalized format names");
    var venueSettings = new TimecodeSettings { Fps = 25, OffsetSeconds = 1 };
    var venueNow = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    var venueRun = new TimecodeClock();
    venueRun.SetFps(25);
    venueRun.ReChase(new TimeSpan(10, 20, 30), venueNow);
    Check(VenueTimecode.Format(new TimeSpan(1, 2, 3) + TimeSpan.FromSeconds(0.52), 25) == "01:02:03:13",
        "venue timecode prints the venue frame count after the seconds");
    Check(VenueTimecode.PositionAt(venueSettings, venueRun, venueNow, venueNow.AddSeconds(2)) == new TimeSpan(10, 20, 32),
        "venue timecode carries the running clock to a past moment");
    Check(VenueTimecode.LabelAt(new TimecodeSettings { Fps = 25 }, venueRun, venueNow, venueNow.AddSeconds(2)) == "10:20:32:00"
        && venueRun.PositionLabel == "10:20:30:00",
        "venue timecode labels the running clock and its past moment in whole frames");
    Check(VenueTimecode.LabelAt(new TimecodeSettings { Fps = 30 }, new TimecodeClock(), venueNow, venueNow.AddSeconds(-10))
            == VenueTimecode.Format(WallClockTimecode.Position(null, venueNow.AddSeconds(-10), 0), 30),
        "venue timecode falls back to the venue zone's real-world clock when no clock is running");
    var twelveSeconds = ScoreboardTemplates.TimecodeNow("TwelveSeconds");
    var twelveMinutes = ScoreboardTemplates.TimecodeNow("TwelveMinutes");
    var twelveFull = ScoreboardTemplates.TimecodeNow("Twelve");
    Check(twelveSeconds.Length == 11 && (twelveSeconds.EndsWith(" AM", StringComparison.Ordinal) || twelveSeconds.EndsWith(" PM", StringComparison.Ordinal))
        && int.TryParse(twelveSeconds[..2], out var hour12) && hour12 is >= 1 and <= 12
        && (twelveMinutes.EndsWith(" AM", StringComparison.Ordinal) || twelveMinutes.EndsWith(" PM", StringComparison.Ordinal))
        && (twelveFull.EndsWith(" AM", StringComparison.Ordinal) || twelveFull.EndsWith(" PM", StringComparison.Ordinal)),
        "timecode has a 12-hour form with AM or PM");
    var fadeDoc = new SwitcherConsoleDocument
    {
        ActiveProfileId = SwitcherProfiles.Default.Id,
        Bindings = [ new SwitcherBinding { ControlId = faderControl.Id, Command = SwitcherCommandKind.TakeLayout } ]
    };
    fadeDoc.Normalize();
    var fadeRouter = new SwitcherConsoleRouter();
    var fadeStepLow = fadeRouter.Process(fadeDoc, faderControl.Id, 0.3, "panel", crossfadeAvailable: true);
    var fadeStepHigh = fadeRouter.Process(fadeDoc, faderControl.Id, 0.7, "panel", crossfadeAvailable: true);
    Check(fadeStepLow.Count == 1 && fadeStepLow[0].Command == SwitcherCommandKind.CrossfadeLayout && Math.Abs(fadeStepLow[0].Value - 0.3) < 0.001
        && fadeStepHigh.Count == 1 && Math.Abs(fadeStepHigh[0].Value - 0.7) < 0.001,
        "a T-bar fader bound to a layout take sends every crossfade position");
    var midiDeviceDoc = new SwitcherConsoleDocument { MidiDeviceIndex = 2 };
    midiDeviceDoc.Normalize();
    var midiDeviceRound = SwitcherConsoleStore.Deserialize(SwitcherConsoleStore.Serialize(midiDeviceDoc));
    Check(midiDeviceRound is not null && midiDeviceRound.MidiDeviceIndex == 2 && new SwitcherConsoleDocument().MidiDeviceIndex == -1,
        "the switcher document remembers the chosen MIDI device");
    var ccSweepDoc = new SwitcherConsoleDocument
    {
        ActiveProfileId = SwitcherProfiles.Default.Id,
        Bindings = [ new SwitcherBinding { ControlId = "midi:cc:20", Command = SwitcherCommandKind.SetTransitionSeconds, ScaleMax = 5 } ]
    };
    ccSweepDoc.Normalize();
    var ccSweepRouter = new SwitcherConsoleRouter();
    var ccSweepLow = ccSweepRouter.Process(ccSweepDoc, "midi:cc:20", 64);
    var ccSweepHigh = ccSweepRouter.Process(ccSweepDoc, "midi:cc:20", 127);
    Check(ccSweepLow.Count == 1 && ccSweepLow[0].Command == SwitcherCommandKind.SetTransitionSeconds
        && Math.Abs(ccSweepLow[0].Value - 64 / 127.0 * 5) < 0.01
        && ccSweepHigh.Count == 1 && Math.Abs(ccSweepHigh[0].Value - 5) < 0.01,
        "a learned MIDI CC fader sweeps transition seconds from raw controller values");
    Check(Enum.TryParse<SwitcherCommandKind>("ReplayStepBack", out _) && Enum.TryParse<SwitcherCommandKind>("SetReplayCamera", out _)
        && Enum.TryParse<SwitcherCommandKind>("SetCameraSwitchCamera", out _) && Enum.TryParse<SwitcherCommandKind>("SetLayoutState", out _)
        && SwitcherCommands.Info(SwitcherCommandKind.SetReplayCamera).Target2Kind == "replay-fills"
        && SwitcherCommands.Info(SwitcherCommandKind.SetCameraSwitchCamera).Target2Kind == "camera-fills"
        && SwitcherCommands.Info(SwitcherCommandKind.SetLayoutState).Target2Kind == "layouts",
        "switcher commands cover replay step, replay camera, camera switch camera and layout state");
    var nativeDoc = new SwitcherConsoleDocument
    {
        NativeDevice = SwitcherNativeDevice.BlackmagicAtem, NativeHost = " 10.0.0.5 ", NativePort = 9910
    };
    nativeDoc.Normalize();
    var nativeRound = SwitcherConsoleStore.Deserialize(SwitcherConsoleStore.Serialize(nativeDoc));
    Check(nativeRound is not null && nativeRound.NativeDevice == SwitcherNativeDevice.BlackmagicAtem
        && nativeRound.NativeHost == "10.0.0.5" && nativeRound.NativePort == 9910
        && SwitcherNativeNetwork.DefaultAtemPort == 9910 && SwitcherNativeNetwork.DefaultGrassValleyPort == 12345
        && SwitcherNativeNetwork.DefaultKFramePort == 5000,
        "the switcher document remembers its native network device and default ports");
    var kframeDoc = new SwitcherConsoleDocument
    {
        ActiveProfileId = "grass-valley-karrera-frame", NativeDevice = SwitcherNativeDevice.KFrame,
        NativeHost = " 10.0.0.9 ", NativePort = 0
    };
    kframeDoc.Normalize();
    var kframeRound = SwitcherConsoleStore.Deserialize(SwitcherConsoleStore.Serialize(kframeDoc));
    var kframeBindings = SwitcherProfiles.DefaultBindingsFor("grass-valley-karrera-frame");
    Check(kframeRound is not null && kframeRound.NativeDevice == SwitcherNativeDevice.KFrame
        && kframeRound.NativeHost == "10.0.0.9" && kframeRound.ActiveProfileId == "grass-valley-karrera-frame"
        && SwitcherProfiles.Find("grass-valley-karrera-frame").Id == "grass-valley-karrera-frame"
        && kframeBindings.Any(b => b.ControlId == "src-2" && b.Command == SwitcherCommandKind.KFrameCrosspoint && b.Target == "2" && b.Target2 == "PGM-A")
        && kframeBindings.Any(b => b.ControlId == "cut" && b.Command == SwitcherCommandKind.KFrameCut && b.Target == "PGM")
        && kframeBindings.Any(b => b.ControlId == "macro-1" && b.Command == SwitcherCommandKind.KFrameMacro && b.Target == "1")
        && SwitcherCommands.Info(SwitcherCommandKind.KFrameCrosspoint).TargetKind == "kframe-sources"
        && SwitcherCommands.Info(SwitcherCommandKind.KFrameAux).Target2Kind == "kframe-sources",
        "the Karrera frame profile and K-Frame commands save with the native K-Frame device");
    Check(KFrameCpl.TryParseCrosspointTarget("PGM-A", out var kfPid, out var kfDid)
        && kfPid == 0x104A && kfDid == 0x04000003
        && KFrameCpl.TryParseCrosspointTarget("me2-k3", out var kfKeyPid, out var kfKeyDid)
        && kfKeyPid == 0x103A && kfKeyDid == 0x08000021
        && !KFrameCpl.TryParseCrosspointTarget("PGM-Z", out _, out _)
        && KFrameCpl.TryParseTransitionTarget("ME1", out var cutDid) && cutDid == 0x03000000
        && KFrameCpl.TryParseTransitionTarget("ME4-K6", out var autoDid) && autoDid == 0x08000054
        && KFrameCpl.TryReadNumber("12 · CAM 12", 1, 809, out var readSource) && readSource == 12,
        "K-Frame bus, keyer and transition targets map to CPL PIDs and DIDs");
    var kfCross = KFrameCpl.BuildCrosspoint(0x1234, "PGM-A", 12);
    var kfCut = KFrameCpl.BuildTransition(0x1234, "PGM", auto: false);
    var kfAuto = KFrameCpl.BuildTransition(0x1234, "ME2", auto: true);
    var kfMacro = KFrameCpl.BuildMacroPlay(0x0305, 5);
    var kfAux = KFrameCpl.BuildAuxRoute(0x1234, 2, 7);
    var kfEmem = KFrameCpl.BuildEMemRecall(0x1234, 12);
    var kfPanel = KFrameCpl.BuildPanelMemRecall(0x1234, 3);
    Check(kfCross.Length == 26 && kfCross[0] == 0x00 && kfCross[1] == 0x04
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfCross.AsSpan(2)) == 0x1234
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfCross.AsSpan(6)) == 0x0006
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(kfCross.AsSpan(8)) == 10
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(kfCross.AsSpan(12)) == 18
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfCross.AsSpan(16)) == 0x104A
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfCross.AsSpan(18)) == 0x0100
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(kfCross.AsSpan(20)) == 0x04000003
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfCross.AsSpan(24)) == 12
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfCut.AsSpan(16)) == 0x0044
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(kfCut.AsSpan(20)) == 0x03000003
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfAuto.AsSpan(16)) == 0x0043
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(kfAuto.AsSpan(20)) == 0x03000001
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfMacro.AsSpan(16)) == 0x0002
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(kfMacro.AsSpan(20)) == 0x77000000
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfMacro.AsSpan(24)) == 4
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfAux.AsSpan(16)) == 0x007E
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(kfAux.AsSpan(20)) == 0x19000101
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfAux.AsSpan(24)) == 7 && kfAux[27] == 1
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfEmem.AsSpan(16)) == 0x0041
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(kfEmem.AsSpan(20)) == 0x35000001
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfEmem.AsSpan(28)) == 12
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfPanel.AsSpan(16)) == 0x14D2
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(kfPanel.AsSpan(20)) == 0x22000000
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfPanel.AsSpan(24)) == 3,
        "K-Frame CPL command builders emit crosspoint, CUT/AUTO, macro, AUX, E-MEM and panel memory packets");
    var kfAuth = KFrameCpl.BuildAuthPayload(3, "ScorePlus");
    var kfSub = KFrameCpl.BuildSubscribePayload(0x01FE,
        [0, 2, 0, 4, 0, 2, 0, 0, 0, 0], [0, 8, 0, 1, 1, 0, 0, 1]);
    Check(kfAuth.Length == 26 && kfAuth[0] == 0 && kfAuth[1] == 2 && kfAuth[2] == 0 && kfAuth[3] == 0x1F
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfAuth.AsSpan(12)) == 3
        && System.Text.Encoding.ASCII.GetString(kfAuth, 16, 9) == "ScorePlus"
        && kfSub.Length == 48 && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfSub.AsSpan(2)) == 8
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfSub.AsSpan(28)) == 0x01FE
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kfSub.AsSpan(40)) == 0x0008,
        "K-Frame TCP auth and subscribe payloads match the CPL session layout");
    var kfSession = KFrameCpl.BuildSessionFrame(kfCross.AsSpan(4).ToArray());
    var kfStreamBuffer = new byte[kfSession.Length];
    Buffer.BlockCopy(kfSession, 0, kfStreamBuffer, 0, kfSession.Length);
    var kfFrames = KFrameCpl.ReadSessionFrames(ref kfStreamBuffer);
    Check(kfFrames.Count == 1 && kfFrames[0].Length == kfCross.Length - 4 && kfStreamBuffer.Length == 0
        && kfSession[0] == 0xB9 && kfSession[1] == 0x91 && kfSession[2] == 0x6F && kfSession[3] == 0x84
        && kfSession[^4] == 0x37 && kfSession[^3] == 0x62 && kfSession[^2] == 0xC5 && kfSession[^1] == 0xD9,
        "K-Frame TCP session framing wraps and unwraps CPL payloads");
    var kfState = new KFrameState();
    var kfBusPayload = new byte[12 + 24];
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(kfBusPayload.AsSpan(0), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(kfBusPayload.AsSpan(2), 0x0010);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(kfBusPayload.AsSpan(4), 24);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(kfBusPayload.AsSpan(8), 31);
    var kfPb = 12;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(kfBusPayload.AsSpan(kfPb + 8), 0x104A);
    kfBusPayload[kfPb + 12] = 0x04;
    kfBusPayload[kfPb + 15] = 0x03;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(kfBusPayload.AsSpan(kfPb + 20), 5);
    var kfFirst = KFrameCpl.ParsePayload(kfBusPayload, kfState);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(kfBusPayload.AsSpan(kfPb + 20), 7);
    var kfSecond = KFrameCpl.ParsePayload(kfBusPayload, kfState);
    Check(kfFirst.Count == 0 && kfSecond.Any(e => e.ControlId == "kframe:bus:PGM-A:7")
        && kfSecond.Any(e => e.ControlId == "kframe:pgm:7") && kfState.BusSource("PGM-A") == 7,
        "K-Frame ME bus responses become learnable controls after the initial state dump");
    var kfNamesPayload = new byte[12 + 61];
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(kfNamesPayload.AsSpan(0), 1);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(kfNamesPayload.AsSpan(2), 0x0010);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(kfNamesPayload.AsSpan(4), 61);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(kfNamesPayload.AsSpan(kfPb), 0x020B);
    var kfWrapper = kfPb + 16;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(kfNamesPayload.AsSpan(kfWrapper + 10), 33);
    var kfRec = kfWrapper + 12;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(kfNamesPayload.AsSpan(kfRec), 5);
    var kfStrings = System.Text.Encoding.ASCII.GetBytes("OLED\0SH\0ENG\0PANEL\0MENU\0\0");
    Buffer.BlockCopy(kfStrings, 0, kfNamesPayload, kfRec + 9, kfStrings.Length);
    _ = KFrameCpl.ParsePayload(kfNamesPayload, kfState);
    Check(kfState.SourceName(5) == "PANEL" && kfState.SourceChoices(6)[4] == "5 · PANEL"
        && kfState.LabelsVersion > 0,
        "K-Frame source name responses show the frame's own source names");
    var labelDoc = new SwitcherConsoleDocument
    {
        ActiveProfileId = SwitcherProfiles.Default.Id,
        Bindings = [ new SwitcherBinding { ControlId = "input-1", Command = SwitcherCommandKind.PreviewCamera, Target = "1", LedLabel = "CAM 1" } ]
    };
    labelDoc.Normalize();
    var labelRound = SwitcherConsoleStore.Deserialize(SwitcherConsoleStore.Serialize(labelDoc));
    Check(labelDoc.LabelOutput && labelRound is not null && labelRound.LabelOutput
        && SwitcherLabels.TextFor(labelDoc, "input-1") == "CAM 1"
        && SwitcherLabels.TextFor(labelDoc, "input-2") == "INPUT 2"
        && SwitcherLabels.Line("input-1", "CAM 1") == "LABEL input-1 CAM 1"
        && SwitcherLabels.Line("input-1", "A\nB") == "LABEL input-1 A B"
        && SwitcherLabels.AtemInputSource("input-3", out var atemSource) && atemSource == 3
        && !SwitcherLabels.AtemInputSource("cut", out _) && !SwitcherLabels.AtemInputSource("input-21", out _)
        && SwitcherLabels.AtemName("WIDE CAMERA 12345678901234567890").Length == 20
        && SwitcherLabels.AtemShortName("CAMERA 1") == "CAA1"
        && SwitcherLabels.AtemShortName("WIDE") == "WIDE",
        "LED labels reach hardware panels and tie to ATEM input source names");
    var atemNameBlock = SwitcherNativeNetwork.AtemInputNameBlock(2, "CAM 2", "CAMERA 2");
    Check(atemNameBlock.Length == 40 && System.Text.Encoding.ASCII.GetString(atemNameBlock, 4, 4) == "CInL"
        && atemNameBlock[0] == 0 && atemNameBlock[1] == 40 && atemNameBlock[8] == 0x03
        && atemNameBlock[10] == 0 && atemNameBlock[11] == 2
        && System.Text.Encoding.ASCII.GetString(atemNameBlock, 12, 5) == "CAM 2"
        && System.Text.Encoding.ASCII.GetString(atemNameBlock, 32, 4) == "CAA2",
        "the ATEM input name command carries the LED label as long and short source names");
    var midiLabelDoc = new SwitcherConsoleDocument
    {
        ActiveProfileId = SwitcherProfiles.Default.Id,
        Bindings = [ new SwitcherBinding { ControlId = "input-1", Command = SwitcherCommandKind.PreviewCamera, Target = "1", LedLabel = "CAM 1" } ]
    };
    midiLabelDoc.Normalize();
    var midiLabelEntries = SwitcherLabels.MidiLabelEntries(midiLabelDoc);
    var xctl = SwitcherLabels.XTouchXctlSysEx(0, "CAM 1");
    var mcu = SwitcherLabels.MackieMcuSysEx(1, "CAM 2");
    var xctlAuto = SwitcherLabels.ResolveMidiLabelFormat(SwitcherMidiLabelFormat.Auto, "Behringer X-TOUCH");
    var mcuAuto = SwitcherLabels.ResolveMidiLabelFormat(SwitcherMidiLabelFormat.Auto, "Generic MIDI Port");
    var midiMessages = SwitcherLabels.MidiMessages(SwitcherMidiLabelFormat.XTouchXctl, null, midiLabelEntries.Take(2));
    Check(midiLabelEntries.Count == 8 && midiLabelEntries[0].Slot == 0 && midiLabelEntries[0].Label == "CAM 1"
        && midiLabelEntries[1].Label == "INPUT 2"
        && xctl.Length == 23 && xctl[0] == 0xF0 && xctl[1] == 0x00 && xctl[2] == 0x20 && xctl[3] == 0x32
        && xctl[4] == 0x14 && xctl[5] == 0x4C && xctl[6] == 0 && xctl[7] == 0 && xctl[^1] == 0xF7
        && System.Text.Encoding.ASCII.GetString(xctl, 8, 5) == "CAM 1"
        && mcu.Length == 15 && mcu[0] == 0xF0 && mcu[6] == 1 && System.Text.Encoding.ASCII.GetString(mcu, 7, 5) == "CAM 2" && mcu[^1] == 0xF7
        && xctlAuto == SwitcherMidiLabelFormat.XTouchXctl && mcuAuto == SwitcherMidiLabelFormat.MackieMcu
        && midiMessages.Count == 2 && midiMessages[0][6] == 0 && midiMessages[1][6] == 1,
        "LED labels build X-Touch Xctl and Mackie MCU display messages for MIDI consoles");
    var midiLabelSettings = new SwitcherConsoleDocument { MidiLabelDeviceIndex = 3, MidiLabelFormat = SwitcherMidiLabelFormat.MackieMcu };
    midiLabelSettings.Normalize();
    var midiLabelSettingsRound = SwitcherConsoleStore.Deserialize(SwitcherConsoleStore.Serialize(midiLabelSettings));
    Check(midiLabelSettingsRound is not null && midiLabelSettingsRound.MidiLabelDeviceIndex == 3
        && midiLabelSettingsRound.MidiLabelFormat == SwitcherMidiLabelFormat.MackieMcu
        && new SwitcherConsoleDocument().MidiLabelDeviceIndex == -1
        && new SwitcherConsoleDocument().MidiLabelFormat == SwitcherMidiLabelFormat.Auto,
        "the switcher document remembers the MIDI label output device and format");
    Check(new SwitcherConsoleDocument().EnableStreamDeck
        && SwitcherProfiles.All.Any(profile => profile.Id == "stream-deck-usb" && profile.Control("deck:key:1") is not null),
        "a Stream Deck USB profile offers key controls and USB Stream Deck use is on by default");
    Check(new SwitcherConsoleDocument().EnableMidiLights && new SwitcherConsoleDocument().MidiLedDeviceIndex == -1
        && SwitcherMidi.TryParseControlId("midi:note:36", out var ledNote, out var ledNumber) && ledNote && ledNumber == 36
        && SwitcherMidi.TryParseControlId("midi:cc:7", out var ledCc, out var ledCcNumber) && !ledCc && ledCcNumber == 7
        && !SwitcherMidi.TryParseControlId("deck:key:1", out _, out _),
        "MIDI LED feedback reads note and CC control ids and is on by default");
    var lightDoc = new SwitcherConsoleDocument { EnableMidiLights = true, MidiLedDeviceIndex = 2 };
    lightDoc.Normalize();
    var lightRound = SwitcherConsoleStore.Deserialize(SwitcherConsoleStore.Serialize(lightDoc));
    Check(lightRound is not null && lightRound.EnableMidiLights && lightRound.MidiLedDeviceIndex == 2,
        "the switcher document remembers the MIDI lights output device");
    Check(new SwitcherConsoleDocument().EnableLoupedeck
        && SwitcherProfiles.Find("loupedeck-live").Control("loup:btn:1") is not null
        && SwitcherProfiles.Find("loupedeck-live").DefaultBindings.Any(binding => binding.ControlId == "loup:btn:9"
            && binding.Command == SwitcherCommandKind.CutCamera),
        "a Loupedeck USB profile offers button controls and USB Loupedeck use is on by default");
    Check(new SwitcherConsoleDocument().EnableUsbHid && new SwitcherConsoleDocument().EnableGlobalKeys
        && SwitcherProfiles.Find("generic-hid").Control("hid:btn:1") is not null
        && SwitcherProfiles.Find("generic-hid").Control("hid:axis:1") is not null
        && SwitcherProfiles.Find("loupedeck-live").Control("loup:touch:1") is not null
        && SwitcherProfiles.Find("loupedeck-live").Control("loup:dial:1:cw") is not null
        && SwitcherProfiles.Find("loupedeck-live").Control("loup:dial:1:ccw") is not null
        && SwitcherProfiles.Find("loupedeck-live").Control("loup:touch:15") is not null
        && SwitcherProfiles.Find("loupedeck-live").Control("loup:touch:16") is not null,
        "the USB HID and Loupedeck profiles offer buttons, axes, touch zones, dials and CT wheel zones by default");
    var loupExtraDefaults = new SwitcherConsoleDocument();
    var loupExtraDoc = new SwitcherConsoleDocument
    {
        LoupedeckHost = "  ws://100.127.1.1  ", LoupedeckBrightness = 2.5, LoupedeckVibration = false
    };
    loupExtraDoc.Normalize();
    var loupExtraRound = SwitcherConsoleStore.Deserialize(SwitcherConsoleStore.Serialize(loupExtraDoc));
    var loupLow = new SwitcherConsoleDocument { LoupedeckBrightness = -3 };
    loupLow.Normalize();
    var loupNotFinite = new SwitcherConsoleDocument { LoupedeckBrightness = double.NaN };
    loupNotFinite.Normalize();
    Check(loupExtraDefaults.LoupedeckHost == "" && loupExtraDefaults.LoupedeckBrightness == 1.0
        && loupExtraDefaults.LoupedeckVibration
        && loupExtraDoc.LoupedeckHost == "ws://100.127.1.1" && loupExtraDoc.LoupedeckBrightness == 1.0
        && !loupExtraDoc.LoupedeckVibration
        && loupExtraRound is not null && loupExtraRound.LoupedeckHost == "ws://100.127.1.1"
        && loupExtraRound.LoupedeckBrightness == 1.0 && !loupExtraRound.LoupedeckVibration
        && loupLow.LoupedeckBrightness == 0 && loupNotFinite.LoupedeckBrightness == 1.0,
        "the switcher document remembers the Loupedeck network host, brightness and vibration options");
    var plusProfile = SwitcherProfiles.Find("stream-deck-plus");
    Check(plusProfile is not null
        && plusProfile.Control("deck:key:1") is not null
        && plusProfile.Control("deck:dial:1:cw") is not null && plusProfile.Control("deck:dial:1:ccw") is not null
        && plusProfile.Control("deck:dial:1:push") is not null && plusProfile.Control("deck:dial:4:push") is not null
        && plusProfile.Control("deck:touch:1") is not null && plusProfile.Control("deck:touch:4") is not null
        && plusProfile.DefaultBindings.Any(binding => binding.ControlId == "deck:dial:1:push")
        && plusProfile.DefaultBindings.Any(binding => binding.ControlId == "deck:touch:2"),
        "a Stream Deck + profile offers keys, dial turns, dial presses and touch strip zones");
    var mixPath = Path.Combine(Path.GetTempPath(), "scoreplus-livemix-" + Guid.NewGuid().ToString("N") + ".json");
    var mixCatalog = new ScorebugCatalog(mixPath);
    var mixLayoutId = mixCatalog.Layout.Id;
    mixCatalog.SetLiveMix(mixLayoutId, 0.4);
    var mixSet = mixCatalog.LiveMixLayoutId == mixLayoutId && Math.Abs(mixCatalog.LiveMixProgress - 0.4) < 0.001;
    mixCatalog.SetLiveMix(mixLayoutId, 2.0);
    var mixClamped = Math.Abs(mixCatalog.LiveMixProgress - 1.0) < 0.001;
    mixCatalog.SetLiveMix(null, 0);
    Check(mixSet && mixClamped && mixCatalog.LiveMixLayoutId is null && mixCatalog.LiveMixProgress == 0
        && !File.Exists(mixPath),
        "the catalog mixes live and preview layouts at a progress without saving");
    var statePath = Path.Combine(Path.GetTempPath(), "scoreplus-states-" + Guid.NewGuid().ToString("N") + ".json");
    var stateCatalog = new ScorebugCatalog(statePath);
    var stateLayoutId = stateCatalog.Layout.Id;
    stateCatalog.AddLayoutState(stateLayoutId, "One", out var stateOne);
    stateCatalog.AddLayoutState(stateLayoutId, "Two", out var stateTwo);
    stateCatalog.ApplyLayoutState(stateLayoutId, stateOne);
    var stateTakeFlag = stateCatalog.Layout.PublishedMotion?.StateChange == true;
    var statesUpdated = stateCatalog.UpdateLayoutStates(stateLayoutId, [ScorebugLayout.MainStateId, stateOne, stateTwo]);
    Check(stateTakeFlag && statesUpdated,
        "a state take is marked as a state change and selected states save together");
    try { File.Delete(statePath); } catch { }
}

// Replay timecode frame field: a 60 fps frame 51 prints :51, and the clip rate overrides the
// venue clock rate while a shorter format still prints the shorter clock.
Check(VenueTimecode.Format(new TimeSpan(1, 2, 3) + TimeSpan.FromMilliseconds(850), 60) == "01:02:03:51",
    "a 60 fps replay timecode prints the real frame number (:51) after HH:MM:SS");
Check(VenueTimecode.Format(new TimeSpan(0, 0, 0) + TimeSpan.FromMilliseconds(850), 60) == "00:00:00:51"
    && VenueTimecode.Format(new TimeSpan(0, 0, 0) + TimeSpan.FromMilliseconds(850), 30) == "00:00:00:25",
    "replay timecode frame numbers follow the clip rate (60 fps vs 30 fps)");
Check(VenueTimecode.Format(TimeSpan.FromSeconds(0.5), 120) == "00:00:00:060"
    && VenueTimecode.Format(TimeSpan.FromSeconds(0.5), 240) == "00:00:00:120"
    && VenueTimecode.Format(TimeSpan.FromSeconds(0.5), 240, "Seconds") == "00:00:00",
    "timecodes above 99 fps print a three-digit frame field and keep shorter formats short");
Check(VenueTimecode.Format(TimeSpan.FromSeconds(1) - TimeSpan.FromTicks(10000), 240) == "00:00:00:239"
    && VenueTimecode.Format(TimeSpan.FromSeconds(1), 240) == "00:00:01:000"
    && VenueTimecode.Format(TimeSpan.FromSeconds(1) - TimeSpan.FromTicks(10000), 120) == "00:00:00:119",
    "240 fps timecode runs frames 000 to 239 and rolls over at the next second");
var highRateClock = new TimecodeClock();
highRateClock.SetFps(240);
var highRateSettings = new TimecodeSettings { Fps = 480 };
highRateSettings.Normalize();
Check(highRateClock.Fps == 240 && highRateSettings.Fps == 240,
    "the venue timecode accepts up to 240 fps and clamps higher rates");
var replayVenueNow = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
var replayVenueClock = new TimecodeClock();
replayVenueClock.SetFps(25);
replayVenueClock.ReChase(new TimeSpan(10, 20, 30), replayVenueNow);
Check(VenueTimecode.LabelAt(new TimecodeSettings { Fps = 25 }, replayVenueClock, replayVenueNow, replayVenueNow.AddMilliseconds(850), 60.0) == "10:20:30:51"
    && VenueTimecode.LabelAt(new TimecodeSettings { Fps = 25 }, replayVenueClock, replayVenueNow, replayVenueNow.AddMilliseconds(850), 60.0, "Seconds") == "10:20:30",
    "a replay timecode plate uses its clip fps and keeps shorter timecode formats");

// Layout and camera hand-over presets include the new transitions, with readable names.
Check(Enum.GetValues<LayoutTransition>().Contains(LayoutTransition.CrossFade)
    && Enum.GetValues<LayoutTransition>().Contains(LayoutTransition.DoorOpen)
    && Enum.GetValues<LayoutTransition>().Contains(LayoutTransition.DoorClose)
    && Enum.GetValues<LayoutTransition>().Contains(LayoutTransition.Flip)
    && Enum.GetValues<LayoutTransition>().Contains(LayoutTransition.Wipe)
    && LayoutMotion.PresetLabel(LayoutTransition.CrossFade) == "Cross fade"
    && LayoutMotion.PresetLabel(LayoutTransition.DoorOpen) == "Door opening"
    && LayoutMotion.PresetLabel(LayoutTransition.DoorClose) == "Door closing"
    && LayoutMotion.PresetLabel(LayoutTransition.Flip) == "Flip"
    && LayoutMotion.PresetLabel(LayoutTransition.Wipe) == "Wipe",
    "layout hand-overs include cross fade, door opening, door closing, flip and wipe");

// Saved teams live outside the current game; their colors and logo build a literal score update.
var teamLogoSource = Path.Combine(Path.GetTempPath(), $"team-logo-{Guid.NewGuid():N}.gif");
try
{
    File.WriteAllBytes(teamLogoSource, [0x47, 0x49, 0x46, 0x38, 0x39, 0x61]);
    var homeTeam = new TeamProfile { Name = "Harbor Hawks", Abbreviation = "hh", PrimaryColor = "#003366", SecondaryColor = "#FFD700", Mascot = "Hawks", Record = "12-4" };
    homeTeam.LogoPath = TeamLibrary.ImportLogo(teamLogoSource, homeTeam.Id);
    homeTeam.Normalize();
    var awayTeam = new TeamProfile { Name = "Ridge Rams", Abbreviation = "RIDR", PrimaryColor = "#FFCC00", SecondaryColor = "#101820" };
    awayTeam.Normalize();
    Check(homeTeam.Abbreviation == "HH" && homeTeam.PrimaryColor == "#FF003366" && homeTeam.SecondaryColor == "#FFFFD700"
        && homeTeam.LogoPath.StartsWith(TeamLibrary.LogoFolder, StringComparison.OrdinalIgnoreCase) && File.Exists(homeTeam.LogoPath),
        "a saved team normalizes its abbreviation and colors and copies its imported logo into TeamLogos");
    TeamLibrary.Save([homeTeam, awayTeam]);
    var loadedTeams = TeamLibrary.Load();
    Check(loadedTeams.Count == 2 && loadedTeams.Any(team => team.Id == homeTeam.Id && team.Name == "Harbor Hawks" && team.Record == "12-4")
        && loadedTeams.Any(team => team.Id == awayTeam.Id && team.PrimaryColor == "#FFFFCC00"),
        "the saved team library round-trips through teams.json");
    var scoreUpdate = TeamScoreUpdate.Build(loadedTeams[0], loadedTeams[1], 7, 3, "FINAL");
    Check(scoreUpdate.Elements.Any(item => item.Name == "Home team panel" && item.Background == "#FF003366")
        && scoreUpdate.Elements.Any(item => item.Name == "Away team panel" && item.Background == "#FFFFCC00")
        && scoreUpdate.Elements.Any(item => item.Name == "Home logo" && item.ImagePath == homeTeam.LogoPath)
        && scoreUpdate.Elements.Any(item => item.Name == "Home score" && item.Content == "7")
        && scoreUpdate.Elements.Any(item => item.Name == "Away score" && item.Content == "3")
        && scoreUpdate.Elements.All(item => !(item.Content ?? "").Contains("{{", StringComparison.Ordinal)),
        "a team score update uses the saved team colors and logo and literal scores without current-game tokens");
}
finally { if (File.Exists(teamLogoSource)) File.Delete(teamLogoSource); }

// New replay commands and the HID replay profile; a centered joystick axis is still and deflection
// produces a signed jog amount.
Check(SwitcherCommands.All.Any(choice => choice.Kind == SwitcherCommandKind.ReplayTake)
    && SwitcherCommands.All.Any(choice => choice.Kind == SwitcherCommandKind.ReplayClear)
    && SwitcherCommands.All.Any(choice => choice.Kind == SwitcherCommandKind.ReplayPlayPause)
    && SwitcherCommands.All.Any(choice => choice.Kind == SwitcherCommandKind.ReplayFrameBack)
    && SwitcherCommands.All.Any(choice => choice.Kind == SwitcherCommandKind.ReplayJog)
    && SwitcherCommands.All.Any(choice => choice.Kind == SwitcherCommandKind.ReplayPreviousCamera),
    "switcher commands include replay transport, stepping, marks, take, clear, jog and camera navigation");
var hidReplayProfile = SwitcherProfiles.Find("generic-hid-replay");
var hidReplayDoc = new SwitcherConsoleDocument
{
    ActiveProfileId = hidReplayProfile?.Id ?? "",
    Bindings = [ new SwitcherBinding { ControlId = "hid:axis:1", Command = SwitcherCommandKind.ReplayJog } ]
};
hidReplayDoc.Normalize();
var hidReplayRouter = new SwitcherConsoleRouter();
var hidCenter = hidReplayRouter.Process(hidReplayDoc, "hid:axis:1", 0.5);
var hidForward = hidReplayRouter.Process(hidReplayDoc, "hid:axis:1", 0.75);
var hidBack = hidReplayRouter.Process(hidReplayDoc, "hid:axis:1", 0.25);
Check(hidReplayProfile is not null
    && hidReplayProfile.Controls.Any(control => control.Kind == SwitcherControlKind.Fader)
    && hidReplayProfile.DefaultBindings.Any(binding => binding.Command == SwitcherCommandKind.ReplayJog)
    && hidReplayProfile.DefaultBindings.Any(binding => binding.Command == SwitcherCommandKind.ReplayTake)
    && hidReplayProfile.DefaultBindings.Any(binding => binding.Command == SwitcherCommandKind.ReplayClear)
    && hidCenter.Count == 1 && Math.Abs(hidCenter[0].Value) < 0.001
    && hidForward.Count == 1 && Math.Abs(hidForward[0].Value - 0.5) < 0.001
    && hidBack.Count == 1 && Math.Abs(hidBack[0].Value + 0.5) < 0.001,
    "the USB gamepad/joystick replay profile maps buttons and a centered jog axis with signed deflection");

// Broadcast desk tools: automation triggers and the display-layout macro step.
var anyTrigger = new MacroAutomationTrigger
{
    Kind = (MacroTriggerKind)99, CameraIndex = 9999, CameraLabel = "  Any   camera ",
    Output = " Any  output ", Transition = " Any   transition "
};
anyTrigger.Normalize();
Check(anyTrigger.Kind == MacroTriggerKind.CameraTaken && anyTrigger.CameraIndex == 999
    && anyTrigger.CameraLabel == "" && anyTrigger.Output == "" && anyTrigger.Transition == "",
    "an automation trigger normalizes any-camera labels, clamps the camera index and drops placeholder filters");
var cameraTrigger = new MacroAutomationTrigger
{
    Kind = MacroTriggerKind.CameraTaken, CameraIndex = 1, CameraLabel = " Sideline ", Output = " PGM "
};
cameraTrigger.Normalize();
var transitionTrigger = new MacroAutomationTrigger { Kind = MacroTriggerKind.TransitionUsed, Transition = " Fade " };
transitionTrigger.Normalize();
Check(cameraTrigger.Summary.Contains("Camera 2") && cameraTrigger.Summary.Contains("Sideline")
    && cameraTrigger.Summary.Contains("PGM") && transitionTrigger.Summary == "Transition · Fade",
    "automation triggers describe their camera, feed/source/PGM and transition filters");
var triggerCopy = transitionTrigger.Copy();
triggerCopy.Transition = "Cut";
Check(transitionTrigger.Transition == "Fade", "a copied automation trigger does not change the original");
var autoMacro = new SavedMacro
{
    Id = "auto1", Label = "Auto", AutomationEnabled = false,
    Triggers = Enumerable.Range(0, 14).Select(_ => cameraTrigger.Copy()).Append(null!).ToList()
};
autoMacro.Normalize();
Check(autoMacro.Triggers.Count == 12 && autoMacro.Triggers.All(trigger => trigger.CameraIndex == 1)
    && !autoMacro.AutomationEnabled && autoMacro.Triggers[0].Output == "PGM",
    "a macro keeps at most 12 automation triggers, drops empty ones and keeps its pause switch");
var autoCopy = autoMacro.Copy();
autoCopy.Triggers[0].Output = "Feed 2";
Check(!autoCopy.AutomationEnabled && autoCopy.Triggers.Count == 12
    && autoMacro.Triggers[0].Output == "PGM" && autoMacro.Triggers[0] != autoCopy.Triggers[0],
    "copying a macro copies its automation triggers independently");
var autoMacroJson = JsonSerializer.Serialize(new SavedMacro
{
    Id = "auto2", Label = "Saved auto", AutomationEnabled = false,
    Triggers = [cameraTrigger, transitionTrigger]
});
var autoMacroBack = JsonSerializer.Deserialize<SavedMacro>(autoMacroJson)!;
Check(autoMacroBack.Triggers.Count == 2 && autoMacroBack.Triggers[0].Kind == MacroTriggerKind.CameraTaken
    && autoMacroBack.Triggers[1].Kind == MacroTriggerKind.TransitionUsed
    && autoMacroBack.Triggers[1].Transition == "Fade" && !autoMacroBack.AutomationEnabled
    && autoMacroJson.Contains("TransitionUsed"),
    "automation triggers save and load as readable trigger kinds in the show file");
var oldAutoMacro = JsonSerializer.Deserialize<SavedMacro>("{\"Id\":\"old\",\"Label\":\"Old\"}")!;
oldAutoMacro.Normalize();
Check(oldAutoMacro.AutomationEnabled && oldAutoMacro.Triggers.Count == 0,
    "an older macro without automation fields loads with automation enabled and no triggers");
var displayLayoutStep = new MacroAction
{
    Kind = MacroActionKind.SwitchLayout, Path = "lay-2", Label = "Arena · Lower third", DisplayId = "disp-1"
};
Check(displayLayoutStep.Summary == "Display layout · Arena · Lower third" && displayLayoutStep.DisplayId == "disp-1",
    "a display-layout macro step names the chosen display layout and keeps its target display");

// Broadcast Core Stage 1: genlock drift rules, latency budgets, replay controller profiles and
// the persisted BroadcastSettings thresholds/budgets.
var clockBase = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
var clockInputs = new[]
{
    new BroadcastClockInput { CameraIndex = 0, Name = "Main", Online = true, MeasuredFps = 60, TargetFps = 60, LastFrameAt = clockBase, ConfiguredOffsetMs = 0 },
    new BroadcastClockInput { CameraIndex = 1, Name = "Cable", Online = true, MeasuredFps = 60, TargetFps = 60, LastFrameAt = clockBase.AddMilliseconds(-4), ConfiguredOffsetMs = 0 },
    new BroadcastClockInput { CameraIndex = 2, Name = "End zone", Online = false, MeasuredFps = 0, TargetFps = 60, LastFrameAt = null }
};
var clockReadings = BroadcastClockRules.Evaluate(clockInputs, 10, 40, clockBase);
Check(clockReadings.Count == 3 && clockReadings[0].State == GenlockState.Locked
    && clockReadings[1].State == GenlockState.Locked && clockReadings[1].DriftMs == 4
    && clockReadings[2].State == GenlockState.Unlocked && clockReadings[2].NeedsAttention,
    "genlock rules lock aligned cameras, measure drift and unlock an offline camera");
Check(BroadcastClockRules.Worst(clockReadings) == GenlockState.Unlocked
    && BroadcastClockRules.Summary(clockReadings).Contains("Unlocked")
    && BroadcastClockRules.Summary(clockReadings).Contains("1/3 need attention"),
    "genlock summary reports the worst state and how many cameras need attention");
var driftWarn = BroadcastClockRules.Evaluate([
    new BroadcastClockInput { CameraIndex = 0, Name = "A", Online = true, MeasuredFps = 60, TargetFps = 60, LastFrameAt = clockBase },
    new BroadcastClockInput { CameraIndex = 1, Name = "B", Online = true, MeasuredFps = 60, TargetFps = 60, LastFrameAt = clockBase.AddMilliseconds(-20) }
], 10, 40, clockBase);
Check(driftWarn[1].State == GenlockState.Warning && driftWarn[1].DriftMs == 20,
    "genlock drift over the warning threshold but under the alarm raises Warning");
var driftAlarm = BroadcastClockRules.Evaluate([
    new BroadcastClockInput { CameraIndex = 0, Name = "A", Online = true, MeasuredFps = 60, TargetFps = 60, LastFrameAt = clockBase },
    new BroadcastClockInput { CameraIndex = 1, Name = "B", Online = true, MeasuredFps = 60, TargetFps = 60, LastFrameAt = clockBase.AddMilliseconds(-55) }
], 10, 40, clockBase);
Check(driftAlarm[1].State == GenlockState.Unlocked && driftAlarm[1].Detail.Contains("alarm"),
    "genlock drift over the alarm threshold unlocks the camera with an alarm detail");
var fpsWarning = BroadcastClockRules.Evaluate([
    new BroadcastClockInput { CameraIndex = 0, Name = "A", Online = true, MeasuredFps = 30, TargetFps = 60, LastFrameAt = clockBase }
], 10, 40, clockBase);
Check(fpsWarning[0].State == GenlockState.Warning && fpsWarning[0].Detail.Contains("30 fps"),
    "a camera running at the wrong frame rate raises a warning even when aligned");
Check(BroadcastClockRules.Evaluate([], 10, 40).Count == 0
    && BroadcastClockRules.Worst([]) == GenlockState.Unknown
    && BroadcastClockRules.Summary([]).Contains("no cameras"),
    "genlock rules handle an empty camera list");

var latencyPass = BroadcastLatencyRules.Evaluate(BroadcastLatencyPath.CameraToReplay, null, 42, 120);
var latencyWarn = BroadcastLatencyRules.Evaluate(BroadcastLatencyPath.ReplayToPgm, "Replay out", 90, 80);
var latencyFail = BroadcastLatencyRules.Evaluate(BroadcastLatencyPath.PgmToStream, null, 1500, 1000);
var latencyUnknown = BroadcastLatencyRules.Evaluate(BroadcastLatencyPath.PgmToVideoboard, null, null, 120);
Check(latencyPass.State == BroadcastBudgetState.Pass && latencyPass.Label == "Camera → replay"
    && latencyPass.Line.StartsWith("PASS") && latencyWarn.State == BroadcastBudgetState.Warn
    && latencyFail.State == BroadcastBudgetState.Fail && latencyUnknown.State == BroadcastBudgetState.Unknown
    && !latencyUnknown.Measured && latencyUnknown.Line.StartsWith("NOT MEASURED"),
    "latency budget rules grade pass, warn, fail and not-measured paths");
Check(BroadcastLatencyRules.Summary([latencyPass, latencyUnknown]).Contains("1/2 within budget")
    && BroadcastLatencyRules.Summary([latencyPass, latencyWarn, latencyFail]).Contains("FAIL")
    && BroadcastLatencyRules.Summary([]).Contains("no paths"),
    "latency summary names the worst state and counts measured paths");

var controllerIds = new[] { "generic-hid", "evs-lsm-via", "evertz-dreamcatcher", "sony-pws-4500", "grass-valley-k2" };
Check(controllerIds.All(id => ReplayControllerProfiles.All.Any(profile => profile.Id == id))
    && ReplayControllerProfiles.Generic.Buttons.Count == 21
    && ReplayControllerProfiles.Generic.Buttons[1] == ReplayPadAction.PlayPause
    && ReplayControllerProfiles.Generic.Buttons[21] == ReplayPadAction.SpeedReset,
    "replay controller profiles include Generic HID and the four vendor templates with all 21 actions mapped");
Check(controllerIds.All(id => ReplayControllerProfiles.Validate(ReplayControllerProfiles.Find(id)).Ok)
    && ReplayControllerProfiles.Find("unknown-profile").Id == "generic-hid"
    && ReplayControllerProfiles.ActionLabel(ReplayPadAction.GoToTc) == "Go To TC",
    "every built-in replay controller profile validates and an unknown profile falls back to Generic HID");
var vendorWarning = ReplayControllerProfiles.Validate(ReplayControllerProfiles.Find("evs-lsm-via"), ["Generic USB Gamepad"]);
var vendorMatch = ReplayControllerProfiles.Validate(ReplayControllerProfiles.Find("evs-lsm-via"), ["EVS LSM-VIA Panel"]);
Check(vendorWarning.Ok && vendorWarning.Warnings.Any(warning => warning.Contains("do not match"))
    && !vendorMatch.Warnings.Any(warning => warning.Contains("do not match")),
    "replay controller validation warns when connected devices do not match the selected vendor");
var brokenProfile = new ReplayControllerProfile { Id = "broken", Name = "Broken", Buttons = new Dictionary<int, ReplayPadAction> { [70] = ReplayPadAction.Take } };
var brokenCheck = ReplayControllerProfiles.Validate(brokenProfile);
Check(!brokenCheck.Ok && brokenCheck.Errors.Any(error => error.Contains("1–64"))
    && brokenCheck.Errors.Any(error => error.Contains("Play / pause"))
    && brokenCheck.Summary.StartsWith("INVALID"),
    "replay controller validation rejects out-of-range buttons and missing required actions");

var broadcastSettings = new BroadcastSettings
{
    DriftWarnMs = 50, DriftAlarmMs = 20, LatencyBudgetCameraToReplayMs = 0,
    LatencyBudgetReplayToPgmMs = double.NaN, LatencyBudgetPgmToStreamMs = 2000,
    LatencyBudgetPgmToVideoboardMs = 999999
};
broadcastSettings.Normalize();
Check(broadcastSettings.DriftWarnMs == 50 && broadcastSettings.DriftAlarmMs == 50
    && broadcastSettings.LatencyBudgetCameraToReplayMs == 120
    && broadcastSettings.LatencyBudgetReplayToPgmMs == 80
    && broadcastSettings.LatencyBudgetPgmToStreamMs == 2000
    && broadcastSettings.LatencyBudgetPgmToVideoboardMs == 60000,
    "broadcast settings normalize drift thresholds and latency budgets");
var broadcastCopy = broadcastSettings.Copy();
broadcastCopy.DriftWarnMs = 1;
broadcastCopy.LatencyBudgetPgmToStreamMs = 1;
Check(broadcastSettings.DriftWarnMs == 50 && broadcastSettings.LatencyBudgetPgmToStreamMs == 2000,
    "copying broadcast settings does not change the original thresholds or budgets");
var broadcastBack = JsonSerializer.Deserialize<BroadcastSettings>(JsonSerializer.Serialize(broadcastSettings))!;
Check(broadcastBack.DriftWarnMs == 50 && broadcastBack.DriftAlarmMs == 50
    && broadcastBack.LatencyBudgetCameraToReplayMs == 120 && broadcastBack.LatencyBudgetPgmToVideoboardMs == 60000,
    "broadcast settings drift thresholds and latency budgets round-trip through JSON");


// ---------- Game stats desk and player calculations ----------
var statsEngine = new GameEngine();
statsEngine.NewGame("football");
Check(statsEngine.Analytics.AutoEnabled && statsEngine.Analytics.CurrentDrive == 1,
    "game stats start with auto tracking on and drive 1");
statsEngine.SetFootballDistance(10);
statsEngine.AdvanceDown();
statsEngine.SetYardsToGo(8);
Check(statsEngine.Analytics.TotalPlays == 1 && statsEngine.Analytics.HomePlays == 1
    && statsEngine.Analytics.Plays[0].Down == 1 && statsEngine.Analytics.Plays[0].Distance == 10
    && statsEngine.Analytics.Plays[0].YardsGained == 2,
    "auto tracking turns 1st & 10 to 2nd & 8 into one 2-yard play with the snap distance");
var autoAdjustEngine = new GameEngine();
autoAdjustEngine.NewGame("football");
autoAdjustEngine.AdvanceDown();
autoAdjustEngine.SetYardsToGo(9);
autoAdjustEngine.SetYardsToGo(8);
Check(autoAdjustEngine.Analytics.Plays.Count == 1 && autoAdjustEngine.Analytics.Plays[0].Down == 1
    && autoAdjustEngine.Analytics.Plays[0].Distance == 10 && autoAdjustEngine.Analytics.Plays[0].YardsGained == 2
    && autoAdjustEngine.Analytics.Plays[0].Description.Contains("1st & 10 → 2nd & 8"),
    "repeated distance edits after Next Down keep one 2-yard play from 1st & 10 to 2nd & 8");
var periodStatsEngine = new GameEngine();
periodStatsEngine.NewGame("football");
periodStatsEngine.SetPossession(true);
periodStatsEngine.RecordGamePlay(new GamePlayRecord { HomeHasBall = true, Period = 1, ClockSeconds = 700, Down = 1, Distance = 10, PlayType = "Pass", YardsGained = 12, AirYards = 8, YardsAfterCatch = 4, PasserName = "QB One", ReceiverName = "WR One" });
periodStatsEngine.SetPossession(false);
periodStatsEngine.SetPeriod(2);
periodStatsEngine.RecordGamePlay(new GamePlayRecord { HomeHasBall = false, Period = 2, ClockSeconds = 600, Down = 2, Distance = 7, PlayType = "Run", YardsGained = 5, AirYards = 0, YardsAfterCatch = 0, RusherName = "RB Two" });
periodStatsEngine.RecordGamePlay(new GamePlayRecord { HomeHasBall = false, Period = 2, ClockSeconds = 500, Down = 1, Distance = 10, PlayType = "Pass", YardsGained = 20, AirYards = 20, PasserName = "QB Two", ReceiverName = "WR Two", IsScoring = true, ScoringHome = false, Points = 6, ScoreType = "Touchdown" });
periodStatsEngine.State.ClockSeconds = 400;
periodStatsEngine.State.ClockRunning = true;
Thread.Sleep(1150);
periodStatsEngine.Tick();
periodStatsEngine.State.ClockRunning = false;
var periodRows = GameStatCalculator.Team(periodStatsEngine.State);
Check(periodRows.Any(stat => stat.Label == "Yards · Quarter 1" && stat.Value == "HOME 12 · AWAY 0")
    && periodRows.Any(stat => stat.Label == "Yards · Quarter 2" && stat.Value == "HOME 0 · AWAY 25")
    && periodRows.Any(stat => stat.Label == "Passing yards · Quarter 2" && stat.Value.Contains("AWAY 20"))
    && periodRows.Any(stat => stat.Label == "Rushing yards · Quarter 2" && stat.Value.Contains("AWAY 5"))
    && periodRows.Any(stat => stat.Label == "Plays · Quarter 1" && stat.Value.Contains("HOME 1"))
    && periodRows.Any(stat => stat.Label == "Points · Quarter 2" && stat.Value.Contains("AWAY 6"))
    && periodRows.Any(stat => stat.Label == "Time of possession · Quarter 1" && stat.Value.Contains("HOME"))
    && periodRows.Any(stat => stat.Label == "Time of possession · Quarter 2" && stat.Value.Contains("AWAY"))
    && periodRows.Any(stat => stat.Label == "Drives"),
    "team stats show yards, passing, rushing, plays, points and possession for each period plus drives");
var driveStatsState = periodStatsEngine.State;
var firstDrive = driveStatsState.Analytics.Drives.FirstOrDefault(drive => drive.Sequence == 1);
Check(firstDrive is not null && firstDrive.Plays >= 1 && firstDrive.Yards == 12 && firstDrive.PassingYards == 12
    && driveStatsState.Analytics.Drives.Any(drive => drive.HomeHasBall == false && drive.Yards == 25),
    "drives are tracked automatically from plays with yards and passing/rushing splits");
var editedDrive = firstDrive!.Copy();
editedDrive.Yards = 44; editedDrive.Plays = 5; editedDrive.Result = "Touchdown"; editedDrive.Notes = "Corrected from film";
Check(periodStatsEngine.SaveDrive(editedDrive), "a drive can be edited by hand");
periodStatsEngine.RecordGamePlay(new GamePlayRecord { HomeHasBall = true, Period = 2, ClockSeconds = 300, Down = 1, Distance = 10, PlayType = "Run", YardsGained = 3, RusherName = "RB One" });
var savedEditedDrive = periodStatsEngine.Analytics.Drives.Single(drive => drive.Sequence == 1);
Check(savedEditedDrive.ManualEdited && savedEditedDrive.Yards == 44 && savedEditedDrive.Result == "Touchdown" && savedEditedDrive.Notes.Contains("film"),
    "a hand-edited drive keeps its values when new plays are tracked");
Check(periodStatsEngine.SetTeamStats(120, 85, 1, 2, 3, 4, 12, 15, 900, 720)
    && periodStatsEngine.State.HomeYards == 120 && periodStatsEngine.State.AwayTurnovers == 2
    && periodStatsEngine.Analytics.HomeDrives == 3 && periodStatsEngine.Analytics.AwayDrives == 4
    && periodStatsEngine.Analytics.TotalPlays == 27 && periodStatsEngine.Analytics.HomePossessionSeconds == 900
    && periodStatsEngine.Analytics.AwayPossessionSeconds == 720,
    "team totals, drives, plays and possession can be edited by hand");
var statTeam = ScoreboardTemplates.Bind("{{TEAM:Total yards}}|{{TEAM:HOME:Total yards}}|{{TEAM:AWAY:Total yards}}", periodStatsEngine.State);
var statPlays = ScoreboardTemplates.Bind("{{TEAM:HOME:Plays}}|{{TEAM:AWAY:Plays}}", periodStatsEngine.State);
var statDrives = ScoreboardTemplates.Bind("{{TEAM:Drives}}|{{TEAM:HOME:Drives}}|{{TEAM:AWAY:Drives}}", periodStatsEngine.State);
var statPeriod = ScoreboardTemplates.Bind("{{TEAM:Yards · Quarter 1}}|{{TEAM:HOME:Yards · Quarter 1}}", periodStatsEngine.State);
Check(statTeam == "HOME 120 · AWAY 85|120|85"
    && statPlays == "12|15"
    && statDrives == "HOME 3 · AWAY 4|3|4"
    && statPeriod == "HOME 12 · AWAY 0|12",
    "team stat tokens print the combined value and each side's value, including per-period rows");
var statDrive = ScoreboardTemplates.Bind("{{DRIVE:HOME:1:Yards}}|{{DRIVE:HOME:1:Result}}|{{DRIVE:HOME:1:Plays}}|{{DRIVE:HOME:1:StartClock}}", periodStatsEngine.State);
var statDriveTotals = ScoreboardTemplates.Bind("{{DRIVE:COUNT}}|{{DRIVE:HOME:COUNT}}|{{DRIVE:AWAY:COUNT}}|{{DRIVE:HOME:AVG_YARDS}}", periodStatsEngine.State);
var statDriveList = StatDataFields.All(periodStatsEngine.State);
Check(statDrive == "44|Touchdown|5|11:40"
    && statDriveTotals.StartsWith("7|3|4|", StringComparison.Ordinal)
    && ScoreboardTemplates.Bind("{{DRIVE:home:1:notes}}", periodStatsEngine.State).Contains("film")
    && statDriveList.Any(option => option.Token == "{{TEAM:HOME:Total yards}}" && option.Label.Contains("Team"))
    && statDriveList.Any(option => option.Token == "{{DRIVE:Yards}}" && option.Label.Contains("Current drive"))
    && statDriveList.Any(option => option.Token == "{{DRIVE:HOME:1:Yards}}" && option.Label.Contains("Drive 1"))
    && statDriveList.Any(option => option.Token == "{{PLAYER:HOME:Name}}"),
    "drive tokens print current, recorded and total drive values, and Stat Data lists team, drive and player choices");
var manualDrive = new GameDriveRecord { Sequence = 9, HomeHasBall = false, StartPeriod = 2, EndPeriod = 2, Plays = 3, Yards = 25, Result = "Punt" };
Check(periodStatsEngine.SaveDrive(manualDrive) && periodStatsEngine.Analytics.Drives.Any(drive => drive.Sequence == 9 && drive.Result == "Punt")
    && periodStatsEngine.RemoveDrive(manualDrive.Id) && !periodStatsEngine.Analytics.Drives.Any(drive => drive.Id == manualDrive.Id),
    "a manual drive can be added and removed");
var driveSavePath = Path.Combine(Path.GetTempPath(), $"game-drives-{Guid.NewGuid():N}.spg");
try
{
    periodStatsEngine.Save(driveSavePath);
    var reloadedDrives = new GameEngine();
    reloadedDrives.Load(driveSavePath);
    Check(reloadedDrives.Analytics.Drives.Any(drive => drive.ManualEdited && drive.Yards == 44)
        && reloadedDrives.Analytics.PeriodPossession.Any(row => row.Period == 2)
        && reloadedDrives.Analytics.Plays.Any(play => play.Drive > 0)
        && reloadedDrives.State.HomeYards == 120,
        "drives, per-period possession and edited team totals save with the game");
}
finally { if (File.Exists(driveSavePath)) File.Delete(driveSavePath); }
statsEngine.SetGameStatsAuto(false);
Check(!statsEngine.Analytics.AutoEnabled, "the auto switch turns automatic play tracking off");
var manualPlay = statsEngine.RecordGamePlay(new GamePlayRecord
{
    HomeHasBall = true, Down = 2, Distance = 8, PlayType = "Pass", Period = 1, ClockSeconds = 300,
    YardsGained = 40, AirYards = 12, YardsAfterCatch = 28,
    PasserName = "QB One", ReceiverName = "WR One",
    IsScoring = true, ScoringHome = true, Points = 6, ScoreType = "Touchdown"
});
Check(statsEngine.State.HomeScore == 6 && statsEngine.Analytics.Plays.Count == 2
    && statsEngine.Analytics.ScoreEvents.Count == 1
    && statsEngine.Analytics.ScoreEvents[0].ScoreType == "Touchdown"
    && statsEngine.Analytics.ScoreEvents[0].HomeScoreAfter == 6
    && statsEngine.Analytics.ScoreEvents[0].PlayId == manualPlay.Id,
    "a manual scoring play adds its score and its scoring-timeline entry");
var playSummaries = GameStatCalculator.PlayerPlaySummaries(statsEngine.State);
var qbLine = playSummaries.FirstOrDefault(line => line.PlayerName == "QB One");
var wrLine = playSummaries.FirstOrDefault(line => line.PlayerName == "WR One");
Check(qbLine is not null && qbLine.PassAttempts == 1 && qbLine.Completions == 1 && qbLine.CompletionPercent == 100
    && wrLine is not null && wrLine.Receptions == 1 && Math.Abs(wrLine.AverageYardsAfterCatch - 28) < 0.001,
    "player play summaries calculate completion percentage and average yards after catch");
var statsRosterPlayer = new RosterPlayer { Name = "Thrower" };
foreach (var (name, value) in new[] { ("Completions", 8), ("Attempts", 12), ("Passing yards", 120), ("Passing TDs", 2),
             ("Interceptions thrown", 1), ("Receptions", 8), ("Yards after catch", 36), ("Rushing yards", 50), ("Carries", 10) })
    statsRosterPlayer.SetStat(name, value);
var derivedPlayer = PlayerStatCalculator.Derived(statsRosterPlayer, "football");
var completionRow = derivedPlayer.FirstOrDefault(stat => stat.Label == "Completion %");
var yacRow = derivedPlayer.FirstOrDefault(stat => stat.Label == "Average yards after catch");
Check(completionRow is not null && completionRow.Value == "66.7%" && completionRow.Detail == "8/12"
    && yacRow is not null && Math.Abs(double.Parse(yacRow.Value, System.Globalization.CultureInfo.InvariantCulture) - 4.5) < 0.001,
    "player derived stats show completion percentage and average yards after catch");
var teamStats = GameStatCalculator.Team(statsEngine.State);
Check(teamStats.Any(stat => stat.Label == "Plays") && teamStats.Any(stat => stat.Label == "Time of possession")
    && teamStats.Any(stat => stat.Label == "Average yards after catch"),
    "game team stats calculate plays, possession and yards after catch");
Check(statsEngine.RemoveGamePlay(manualPlay.Id) && statsEngine.State.HomeScore == 0
    && statsEngine.Analytics.ScoreEvents.Count == 0,
    "removing a scoring play takes its score and timeline entry back off");
statsEngine.Undo();
Check(statsEngine.State.HomeScore == 6 && statsEngine.Analytics.Plays.Any(play => play.Id == manualPlay.Id),
    "undo puts a removed play and score back");
var statsSavePath = Path.Combine(Path.GetTempPath(), $"game-stats-{Guid.NewGuid():N}.spg");
try
{
    statsEngine.Save(statsSavePath);
    var statsReload = new GameEngine();
    statsReload.Load(statsSavePath);
    Check(statsReload.Analytics.AutoEnabled == false && statsReload.Analytics.Plays.Count == 2
        && statsReload.Analytics.ScoreEvents.Count == 1 && statsReload.State.HomeScore == 6,
        "game stats, plays and the scoring timeline save with the game");
}
finally { if (File.Exists(statsSavePath)) File.Delete(statsSavePath); }

var topEngine = new GameEngine();
topEngine.NewGame("football");
topEngine.State.ClockSeconds = 600;
topEngine.State.ClockRunning = true;
Thread.Sleep(1150);
topEngine.Tick();
var topBeforeScore = topEngine.Analytics.HomePossessionSeconds;
Check(topBeforeScore >= 1, "time of possession runs with the game clock");
topEngine.Score(true, 6);
Check(topEngine.Analytics.ScoreEvents.Count == 1 && topEngine.State.HomeScore == 6,
    "a game-control score lands on the scoring timeline");
Thread.Sleep(1150);
topEngine.Tick();
var topLive = topEngine.Analytics.HomePossessionSeconds;
Check(topLive > topBeforeScore, "time of possession keeps accumulating between scoring plays");
topEngine.Undo();
Check(topEngine.State.HomeScore == 0 && topEngine.Analytics.ScoreEvents.Count == 0
    && topEngine.Analytics.HomePossessionSeconds >= topLive,
    "undo removes the score and timeline entry while possession time keeps going");
topEngine.SetPossession(false);
Check(topEngine.Analytics.CurrentDrivePossessionSeconds == 0 && topEngine.Analytics.CurrentDrive >= 2
    && topEngine.Analytics.AwayDrives >= 1,
    "changing possession ends the drive and resets the current drive's possession clock");

// ---------- high-frame-rate LTC and drop-frame timecode ----------
Check(LtcText.Parse("00:00:00:239", 240) is { } ltcHigh && Math.Abs(ltcHigh.TotalSeconds - 239 / 240.0) < 0.0001,
    "LTC parses the 240 fps frame range up to :239");
Check(LtcText.Parse("00:00:00:240", 240) is null && LtcText.Parse("00:00:00:25", 25) is null,
    "LTC rejects frames outside the venue's frame rate");
var ltcDrop = LtcText.Parse("00:01:00;02", 29.97);
Check(ltcDrop is { } dropPos && Math.Abs(dropPos.TotalSeconds - 60.06) < 0.001,
    "LTC drop-frame timecode converts skipped frame labels to real elapsed time");

// ---------- timeout bar geometry ----------
var timeoutState = new GameState { HomeTimeoutLimit = 3, HomeTimeouts = 3 };
var timeoutItem = new ScorebugElement { Name = "Timeouts", Icon = ScorebugIcon.TimeoutBars, Width = 160, Height = 60, IconGap = 6 };
var timeoutCount = TimeoutBarLayout.BarCount(timeoutState, timeoutItem);
var oldTimeoutBar = TimeoutBarLayout.BarExtent(timeoutCount, timeoutItem.Width, TimeoutBarLayout.Gap(timeoutItem, timeoutCount, timeoutItem.Width));
var timeoutExtra = TimeoutBarLayout.ExtraSizeForGapChange(timeoutState, timeoutItem, 12);
timeoutItem.IconGap = 12;
timeoutItem.Width += timeoutExtra;
var newTimeoutBar = TimeoutBarLayout.BarExtent(timeoutCount, timeoutItem.Width, TimeoutBarLayout.Gap(timeoutItem, timeoutCount, timeoutItem.Width));
Check(timeoutExtra > 0 && timeoutItem.Width > 160 && Math.Abs(newTimeoutBar - oldTimeoutBar) < 0.01,
    "a wider timeout gap widens the element instead of shrinking its bars");

// ---------- 3rd/4th down conversions, new-series plays and play edits ----------
var downEngine = new GameEngine();
downEngine.NewGame("football");
downEngine.SetGameStatsAuto(false);
downEngine.SetDown(4);
downEngine.SetFootballDistance(8);
var homeHadBall = downEngine.State.HomePossession;
downEngine.SetPossession(!homeHadBall);
Check(!downEngine.Analytics.Plays.Any(play => play.Down == 4),
    "changing possession on 4th down records no 4th-down try");
var droppedFourth = GameStatCalculator.Team(downEngine.State).First(stat => stat.Label == "4th down conversions");
Check(droppedFourth.Value.Contains('—') && !droppedFourth.Value.Contains("1/"),
    "a 4th-down possession change does not count as a 4th-down attempt");
downEngine.RecordGamePlay(new GamePlayRecord { HomeHasBall = homeHadBall, Down = 4, Distance = 2, YardsGained = 3, PlayType = "Run", Period = 1, ClockSeconds = 100 });
downEngine.RecordGamePlay(new GamePlayRecord { HomeHasBall = homeHadBall, Down = 3, Distance = 5, YardsGained = 5, PlayType = "Pass", Period = 1, ClockSeconds = 110 });
downEngine.RecordGamePlay(new GamePlayRecord { HomeHasBall = !homeHadBall, Down = 3, Distance = 5, YardsGained = 4, PlayType = "Run", Period = 1, ClockSeconds = 120 });
var downStats = GameStatCalculator.Team(downEngine.State);
var thirdDownRow = downStats.First(stat => stat.Label == "3rd down conversions");
var fourthDownRow = downStats.First(stat => stat.Label == "4th down conversions");
Check(thirdDownRow.Value.Contains("1/1 (100.0%)") && thirdDownRow.Value.Contains("0/1 (0.0%)")
    && thirdDownRow.Detail.Contains("1/1") && thirdDownRow.Detail.Contains("0/1")
    && fourthDownRow.Value.Contains("1/1 (100.0%)") && fourthDownRow.Detail.Contains("1/1"),
    "3rd and 4th down conversions show the fraction and the percentage");

var seriesEngine = new GameEngine();
seriesEngine.NewGame("football");
seriesEngine.SetFootballDistance(10);
seriesEngine.SetDown(2);
seriesEngine.SetYardsToGo(8);
seriesEngine.NewSeries();
var seriesPlay = seriesEngine.Analytics.Plays.LastOrDefault();
Check(seriesPlay is not null && seriesPlay.Down == 2 && seriesPlay.Distance == 8
    && seriesPlay.YardsGained == 8 && seriesPlay.YardsAtLeast && seriesPlay.Description.Contains(">=8 yds"),
    "new series records a play with at least the yards to go and a >= sign");
seriesEngine.SetFootballDistance(10);
seriesEngine.SetDown(4);
seriesEngine.SetFootballDownMode(FootballDownMode.Inches);
seriesEngine.NewSeries();
var inchesPlay = seriesEngine.Analytics.Plays.LastOrDefault();
Check(inchesPlay is not null && inchesPlay.Down == 4 && inchesPlay.YardsGained == 9
    && inchesPlay.YardsAtLeast && inchesPlay.Description.Contains(">=9 yds"),
    "inches do not count as a whole yard in a new-series play");
Check(GameStatCalculator.Team(seriesEngine.State).First(stat => stat.Label == "4th down conversions").Value.Contains("1/1 (100.0%)"),
    "a new-series play from 4th down counts as a converted 4th down");
seriesEngine.SetGameStatsAuto(false);
seriesEngine.SetFootballDistance(7);
seriesEngine.SetDown(2);
var playsWithAutoOff = seriesEngine.Analytics.Plays.Count;
seriesEngine.NewSeries();
Check(seriesEngine.Analytics.Plays.Count == playsWithAutoOff,
    "new series records no play when auto tracking is off");

var editEngine = new GameEngine();
editEngine.NewGame("football");
editEngine.SetGameStatsAuto(false);
var editPlay = editEngine.RecordGamePlay(new GamePlayRecord
{
    HomeHasBall = true, Down = 3, Distance = 4, Period = 1, ClockSeconds = 125, PlayType = "Pass",
    YardsGained = 5, PasserName = "QB One", ReceiverName = "WR One"
});
var editSequence = editPlay.Sequence;
var edited = new GamePlayRecord
{
    Id = editPlay.Id, HomeHasBall = false, Down = 3, Distance = 4, Period = 2, ClockSeconds = 65,
    PlayType = "Pass", YardsGained = 12, PasserName = "QB Two", ReceiverName = "WR Two",
    IsScoring = true, ScoringHome = false, Points = 6, ScoreType = "Touchdown"
};
Check(editEngine.UpdateGamePlay(edited) && editEngine.Analytics.Plays.Count == 1
    && editEngine.Analytics.Plays[0].Sequence == editSequence
    && !editEngine.Analytics.Plays[0].HomeHasBall && editEngine.Analytics.Plays[0].ClockSeconds == 65
    && editEngine.Analytics.Plays[0].YardsGained == 12 && editEngine.Analytics.Plays[0].IsScoring
    && editEngine.State.AwayScore == 6 && editEngine.State.HomeScore == 0
    && editEngine.Analytics.ScoreEvents.Count == 1 && editEngine.Analytics.ScoreEvents[0].PlayId == editPlay.Id
    && editEngine.Analytics.HomePlays == 0 && editEngine.Analytics.AwayPlays == 1,
    "editing an existing play updates its fields, team, score and timeline entry");
editEngine.UpdateGamePlay(new GamePlayRecord
{
    Id = editPlay.Id, HomeHasBall = false, Down = 3, Distance = 4, Period = 2, ClockSeconds = 65,
    PlayType = "Pass", YardsGained = 12, PasserName = "QB Two", ReceiverName = "WR Two",
    IsScoring = false, Points = 0
});
Check(editEngine.State.AwayScore == 0 && editEngine.Analytics.ScoreEvents.Count == 0
    && !editEngine.Analytics.Plays[0].IsScoring,
    "editing a scoring play to a normal play takes its score and timeline entry back off");
Check(!editEngine.UpdateGamePlay(new GamePlayRecord { Id = "missing" }) && editEngine.Undo()
    && editEngine.State.AwayScore == 6 && editEngine.Analytics.ScoreEvents.Count == 1,
    "editing an unknown play fails and Undo brings an edited play's score back");

var calcEngine = new GameEngine();
calcEngine.NewGame("football");
var calcPlayer = new RosterPlayer { Number = 12, Name = "Thrower" };
calcPlayer.SetStat("Completions", 8);
calcPlayer.SetStat("Attempts", 12);
calcEngine.State.HomePlayer = new SelectedPlayer
{
    Number = 12, Name = "Thrower",
    Stats = calcPlayer.Stats.Select(stat => stat with { Id = Guid.NewGuid().ToString("N") }).ToList()
};
var calcRoster = Roster.Create("Calc");
calcRoster.Players.Add(calcPlayer);
var calcFields = PlayerFields.All(calcRoster, "football");
Check(PlayerFields.Read(calcPlayer, "calc:Completion %", "football") == "66.7%"
    && calcEngine.State.HomePlayer.Field("calc:Completion %", "football") == "66.7%"
    && ScoreboardTemplates.Bind("{{PLAYER:HOME:calc:Completion %}}", calcEngine.State) == "66.7%"
    && calcFields.Contains("calc:Completion %") && calcFields.Contains("calc:Yards per carry"),
    "calculated player stats print through player bindings and appear in the Stat Data + field list");

// Stage 2 venue show control checks: canvases, rundowns, game-day bridge, safety and redundancy.
{
    var stage2StorePath = Path.Combine(Path.GetTempPath(), $"venue-stage2-{Guid.NewGuid():N}.json");
    var stage2CatalogPath = Path.Combine(Path.GetTempPath(), $"stage2-catalog-{Guid.NewGuid():N}.json");
    var canvasSplPath = Path.Combine(Path.GetTempPath(), $"nested-{Guid.NewGuid():N}.spl");
    var canvasSpdPath = Path.Combine(Path.GetTempPath(), $"nested-display-{Guid.NewGuid():N}.spd");
    var canvasSpgPath = Path.Combine(Path.GetTempPath(), $"nested-game-{Guid.NewGuid():N}.spg");
    var wtCatalogPath = Path.Combine(Path.GetTempPath(), $"wt-catalog-{Guid.NewGuid():N}.json");
    var wtVenuePath = Path.Combine(Path.GetTempPath(), $"wt-venue-{Guid.NewGuid():N}.json");
    var wtRoundTripCatalogPath = Path.Combine(Path.GetTempPath(), $"wt-roundtrip-{Guid.NewGuid():N}.json");
    var stage2Store = new VenueStore(stage2StorePath);
    var stage2Catalog = new ScorebugCatalog(stage2CatalogPath);
    try
    {
        var channel = new VenueChannel { Name = "Ribbon", DisplayId = stage2Catalog.ActiveDisplay.Id, LayoutId = "old-layout" };
        stage2Store.State.Channels.Add(channel);
        var ribbon = new VenueCanvas
        {
            Name = "Ribbon", ChannelId = channel.Id, DisplayId = stage2Catalog.ActiveDisplay.Id, LayoutId = "l2",
            WidthPx = 2048, HeightPx = 256, Rotation = 90, PixelAspect = 2, TilesX = 4, TilesY = 2,
            Mapping = VenueCanvasMapping.Tile
        };
        stage2Store.State.Canvases.Add(ribbon);
        var ribbonGeometry = VenueCanvasRules.Geometry(ribbon);
        Check(ribbonGeometry.Width == 256 && ribbonGeometry.Height == 2048
            && ribbonGeometry.SourceWidth == 256 && ribbonGeometry.SourceHeight == 4096
            && ribbonGeometry.Tiles.Count == 8 && ribbonGeometry.IsRibbon && ribbonGeometry.Mapping == "Tile"
            && Math.Abs(ribbonGeometry.Tiles[0].Width - 64) < 0.01 && Math.Abs(ribbonGeometry.Tiles[0].Height - 1024) < 0.01
            && ribbonGeometry.Summary.Contains("Ribbon"),
            "venue canvas rotation swaps output, pixel aspect widens the corrected source and tile geometry matches");
        var uhdGeometry = VenueCanvasRules.Geometry(new VenueCanvas { WidthPx = 3840, HeightPx = 2160, TilesX = 2, TilesY = 2 });
        var k8Geometry = VenueCanvasRules.Geometry(new VenueCanvas { WidthPx = 7680, HeightPx = 2160, TilesX = 4, TilesY = 1 });
        Check(uhdGeometry.Is4K && !uhdGeometry.Is8K && uhdGeometry.Tiles.Count == 4 && k8Geometry.Is8K && k8Geometry.Tiles.Count == 4,
            "venue canvas recognises 4K and 8K tiled surfaces");
        Check(VenueCanvasRules.ApplyToChannel(stage2Store.State, ribbon) && channel.LayoutId == "l2",
            "a venue canvas binds its layout to the matching venue channel");
        stage2Store.Save();
        var ribbonReloaded = VenueStore.Load(stage2StorePath);
        var reloadedCanvas = ribbonReloaded.State.Canvases.Single();
        Check(reloadedCanvas.Rotation == 90 && Math.Abs(reloadedCanvas.PixelAspect - 2) < 0.001 && reloadedCanvas.TilesX == 4 && reloadedCanvas.TilesY == 2,
            "venue canvases persist in venue.json");

        // Stage 2 follow-up: canvas mapping reaches the real output picture.
        var fillMap = VenueCanvasRules.Map(VenueCanvasRules.Geometry(new VenueCanvas { WidthPx = 1920, HeightPx = 1080, Mapping = VenueCanvasMapping.Fill }), 1000, 1000);
        Check(fillMap.CorrectedWidth == 1920 && fillMap.CorrectedHeight == 1080 && fillMap.Placements.Count == 1
            && Math.Abs(fillMap.Placements[0].X) < 0.01 && Math.Abs(fillMap.Placements[0].Width - 1920) < 0.01
            && Math.Abs(fillMap.Placements[0].Height - 1080) < 0.01,
            "venue canvas Fill stretches the layout across the whole corrected board");
        var fitMap = VenueCanvasRules.Map(VenueCanvasRules.Geometry(new VenueCanvas { WidthPx = 1920, HeightPx = 1080, Mapping = VenueCanvasMapping.Fit }), 1000, 1000);
        Check(Math.Abs(fitMap.Placements[0].Width - 1080) < 0.01 && Math.Abs(fitMap.Placements[0].Height - 1080) < 0.01
            && Math.Abs(fitMap.Placements[0].X - 420) < 0.01 && Math.Abs(fitMap.Placements[0].Y) < 0.01,
            "venue canvas Fit keeps the layout shape and centres it on the board");
        var cropMap = VenueCanvasRules.Map(VenueCanvasRules.Geometry(new VenueCanvas { WidthPx = 1920, HeightPx = 1080, Mapping = VenueCanvasMapping.Crop }), 1000, 1000);
        Check(Math.Abs(cropMap.Placements[0].Width - 1920) < 0.01 && Math.Abs(cropMap.Placements[0].Height - 1080) < 0.01
            && Math.Abs(cropMap.Placements[0].SourceHeight - 0.5625) < 0.001 && Math.Abs(cropMap.Placements[0].SourceY - 0.21875) < 0.001,
            "venue canvas Crop covers the board and trims the overflow evenly");
        var tileMap = VenueCanvasRules.Map(VenueCanvasRules.Geometry(new VenueCanvas { WidthPx = 1920, HeightPx = 1080, Mapping = VenueCanvasMapping.Tile }), 1000, 1000);
        Check(tileMap.Placements.Count == 2 && Math.Abs(tileMap.Placements[0].Width - 1080) < 0.01
            && Math.Abs(tileMap.Placements[1].X - 1080) < 0.01 && Math.Abs(tileMap.Placements[1].Height - 1080) < 0.01,
            "venue canvas Tile repeats the layout along the long axis of the board");
        var ribbonMap = VenueCanvasRules.Map(VenueCanvasRules.Geometry(new VenueCanvas { WidthPx = 2048, HeightPx = 256, Rotation = 90, PixelAspect = 2 }), 1920, 1080);
        Check(ribbonMap.CorrectedWidth == 4096 && ribbonMap.CorrectedHeight == 256 && ribbonMap.OutputWidth == 256 && ribbonMap.OutputHeight == 2048
            && Math.Abs(ribbonMap.OutputScaleX - 1) < 0.001 && Math.Abs(ribbonMap.OutputScaleY - 0.5) < 0.001,
            "venue canvas Map rotates the corrected board into the output raster");
        Check(VenueCanvasRules.CanvasForChannel(stage2Store.State, channel.Id)?.Id == ribbon.Id
            && VenueCanvasRules.CanvasForChannel(stage2Store.State, "no-such-channel") is null
            && VenueCanvasRules.CanvasForDisplay(stage2Store.State, stage2Catalog.ActiveDisplay.Id)?.Id == ribbon.Id
            && VenueCanvasRules.Signature(ribbon).Contains("Tile") && VenueCanvasRules.Signature(null) == "",
            "venue canvas lookup binds a channel and its display and reports a change signature");
        var lobbyChannel = new VenueChannel { Name = "Lobby", DisplayId = "" };
        stage2Store.State.Channels.Add(lobbyChannel);
        Check(VenueCanvasRules.CanvasForChannel(stage2Store.State, lobbyChannel.Id) is null,
            "a venue channel with no canvas keeps plain output");
        stage2Store.State.Channels.Remove(lobbyChannel);

        // Nested layout crop and transparent background save in every file type and sync.
        var nestedSource = new ScorebugLayout { Name = "Live wrapper" };
        nestedSource.Elements.Add(new ScorebugElement
        {
            Name = "Live box", Kind = ScorebugElementKind.Layout, NestedLayoutId = "source-layout",
            NestedPreserveAspect = true, TransparentBackground = true,
            NestedCropLeft = 0.1, NestedCropTop = 0.2, NestedCropRight = 0.15, NestedCropBottom = 0.05
        });
        ScorebugFiles.SaveLayout(canvasSplPath, nestedSource);
        var splItem = ScorebugFiles.LoadLayout(canvasSplPath)!.Elements.Single();
        Check(splItem.Kind == ScorebugElementKind.Layout && splItem.TransparentBackground && splItem.NestedPreserveAspect
            && splItem.NestedLayoutId == "source-layout" && Math.Abs(splItem.NestedCropLeft - 0.1) < 0.0001
            && Math.Abs(splItem.NestedCropTop - 0.2) < 0.0001 && Math.Abs(splItem.NestedCropRight - 0.15) < 0.0001
            && Math.Abs(splItem.NestedCropBottom - 0.05) < 0.0001,
            "a .spl file keeps a nested layout's crop and transparent background");
        var nestedDisplaySource = new ScorebugDisplay { Name = "Nested display" };
        nestedDisplaySource.Layouts.Add(nestedSource);
        ScorebugFiles.SaveDisplay(canvasSpdPath, nestedDisplaySource);
        var spdItem = ScorebugFiles.LoadDisplay(canvasSpdPath)!.Layouts.Single().Elements.Single();
        Check(spdItem.TransparentBackground && Math.Abs(spdItem.NestedCropLeft - 0.1) < 0.0001
            && Math.Abs(spdItem.NestedCropRight - 0.15) < 0.0001 && Math.Abs(spdItem.NestedCropBottom - 0.05) < 0.0001,
            "a .spd file keeps a nested layout's crop and transparent background");
        var nestedDesign = new ScorebugDocument { Displays = [nestedDisplaySource], ActiveDisplayIndex = 0 };
        var gameForFile = new GameEngine(); gameForFile.NewGame("football");
        File.WriteAllText(canvasSpgPath, GameFiles.Serialize(gameForFile.State, nestedDesign, stage2Store.State));
        var spgDocument = GameFiles.ReadDocument(canvasSpgPath);
        var spgItem = spgDocument.Design?.Displays[0].Layouts[0].Elements.Single();
        var spgCanvas = spgDocument.Venue?.Canvases.SingleOrDefault(item => item.Id == ribbon.Id);
        Check(spgItem is not null && spgItem.TransparentBackground && Math.Abs(spgItem.NestedCropLeft - 0.1) < 0.0001
            && Math.Abs(spgItem.NestedCropTop - 0.2) < 0.0001 && Math.Abs(spgItem.NestedCropRight - 0.15) < 0.0001
            && spgCanvas is { Rotation: 90, TilesX: 4, TilesY: 2, Mapping: VenueCanvasMapping.Tile }
            && Math.Abs(spgCanvas.PixelAspect - 2) < 0.001,
            "a .spg file carries the nested layout crop and transparent background with the venue canvas");
        var clampCatalog = new ScorebugCatalog(wtCatalogPath);
        clampCatalog.Update(layout =>
        {
            layout.Elements.Clear();
            layout.Elements.Add(new ScorebugElement
            {
                Kind = ScorebugElementKind.Layout, NestedLayoutId = "src", TransparentBackground = true,
                NestedPreserveAspect = true, NestedCropLeft = 0.49, NestedCropTop = 0.49, NestedCropRight = 0.49, NestedCropBottom = 0.49
            });
        });
        var clampItem = clampCatalog.ActiveDisplay.Layouts[clampCatalog.ActiveDisplay.ActiveIndex].Elements.Single();
        Check(Math.Abs(clampItem.NestedCropLeft - 0.49) < 0.0001 && Math.Abs(clampItem.NestedCropTop - 0.49) < 0.0001
            && Math.Abs(clampItem.NestedCropRight - 0.41) < 0.001 && Math.Abs(clampItem.NestedCropBottom - 0.41) < 0.001,
            "nested layout crop clamps each edge and keeps at least ten percent of the source");
        var wtOptions = new JsonSerializerOptions();
        wtOptions.Converters.Add(new JsonStringEnumConverter());
        var designJson = JsonSerializer.Serialize(clampCatalog.ExportDocument(), wtOptions);
        var wtCatalog = new ScorebugCatalog(wtRoundTripCatalogPath);
        wtCatalog.ApplyDocument(JsonSerializer.Deserialize<ScorebugDocument>(designJson, wtOptions));
        var wtItem = wtCatalog.ActiveDisplay.Layouts[wtCatalog.ActiveDisplay.ActiveIndex].Elements.Single();
        var venueJson = JsonSerializer.Serialize(stage2Store.State, wtOptions);
        var wtVenueStore = new VenueStore(wtVenuePath);
        wtVenueStore.Replace(JsonSerializer.Deserialize<VenueState>(venueJson, wtOptions));
        var wtCanvas = VenueCanvasRules.CanvasForChannel(wtVenueStore.State, channel.Id);
        Check(wtItem.Kind == ScorebugElementKind.Layout && wtItem.TransparentBackground && wtItem.NestedPreserveAspect
            && Math.Abs(wtItem.NestedCropLeft - 0.49) < 0.0001 && Math.Abs(wtItem.NestedCropRight - 0.41) < 0.001
            && wtCanvas is { Rotation: 90, TilesX: 4, TilesY: 2, Mapping: VenueCanvasMapping.Tile }
            && Math.Abs(wtCanvas.PixelAspect - 2) < 0.001,
            "Work Together design and venue sections carry nested layout crop and venue canvas geometry");

        // Live layout objects can switch their shown layout, and a canvas resize can leave items put.
        var layoutObjectCatalogPath = Path.Combine(Path.GetTempPath(), $"layout-object-{Guid.NewGuid():N}.json");
        try
        {
            var layoutObjectCatalog = new ScorebugCatalog(layoutObjectCatalogPath);
            var sourceA = layoutObjectCatalog.Layout.Id;
            layoutObjectCatalog.AddLayout("Projection Layout B");
            var sourceB = layoutObjectCatalog.Layout.Id;
            layoutObjectCatalog.AddLayout("Projection Host");
            var hostLayoutId = layoutObjectCatalog.Layout.Id;
            layoutObjectCatalog.Update(layout =>
            {
                layout.Elements.Clear();
                layout.Elements.Add(new ScorebugElement
                {
                    Name = "Projection box", Kind = ScorebugElementKind.Layout, NestedLayoutId = sourceA,
                    X = 100, Y = 50, Width = 400, Height = 300, FontSize = 24
                });
            });
            var layoutObjectId = layoutObjectCatalog.Layout.Elements.Single().Id;
            Check(layoutObjectCatalog.SetLayoutObjectSource(hostLayoutId, layoutObjectId, sourceB)
                && layoutObjectCatalog.FindLayout(hostLayoutId)!.Elements.Single().NestedLayoutId == sourceB,
                "a layout object can switch which layout it shows");
            Check(!layoutObjectCatalog.SetLayoutObjectSource(hostLayoutId, layoutObjectId, hostLayoutId)
                && layoutObjectCatalog.FindLayout(hostLayoutId)!.Elements.Single().NestedLayoutId == sourceB
                && !layoutObjectCatalog.SetLayoutObjectSource(hostLayoutId, layoutObjectId, "missing-layout"),
                "a layout object refuses a loop or a missing target layout");
            var layoutObjectReloaded = new ScorebugCatalog(layoutObjectCatalogPath);
            Check(layoutObjectReloaded.FindLayout(hostLayoutId)!.Elements.Single().NestedLayoutId == sourceB,
                "the layout object source switch saves in the catalog file");
            ScorebugFiles.SaveLayout(canvasSplPath, layoutObjectReloaded.FindLayout(hostLayoutId)!);
            Check(ScorebugFiles.LoadLayout(canvasSplPath)!.Elements.Single().NestedLayoutId == sourceB,
                ".spl saves the switched layout object source");
            var layoutObjectDoc = JsonSerializer.Serialize(layoutObjectReloaded.ExportDocument(), wtOptions);
            var layoutObjectSynced = new ScorebugCatalog(Path.Combine(Path.GetTempPath(), $"layout-object-wt-{Guid.NewGuid():N}.json"));
            layoutObjectSynced.ApplyDocument(JsonSerializer.Deserialize<ScorebugDocument>(layoutObjectDoc, wtOptions));
            Check(layoutObjectSynced.FindLayout(hostLayoutId)?.Elements.Single().NestedLayoutId == sourceB,
                "Work Together design sync carries the switched layout object source");
            var layoutObjectStep = new MacroAction
            {
                Kind = MacroActionKind.LayoutObject, LayoutId = hostLayoutId, Path = layoutObjectId,
                Text = sourceB, Label = "Projection box → Projection Layout B"
            };
            layoutObjectStep.Normalize();
            var layoutObjectStepCopy = layoutObjectStep.Copy();
            Check(layoutObjectStepCopy.Kind == MacroActionKind.LayoutObject
                && layoutObjectStepCopy.LayoutId == hostLayoutId && layoutObjectStepCopy.Path == layoutObjectId
                && layoutObjectStepCopy.Text == sourceB
                && layoutObjectStepCopy.Summary.Contains("Layout object", StringComparison.Ordinal),
                "a macro layout object step keeps its host, object and target through copy and summary");
            var layoutObjectRule = AutomationRules.Normalize([new AutomationRule
            {
                Actions = [new AutomationAction
                {
                    Kind = AutomationActionKind.SetLayoutObject, LayoutId = hostLayoutId,
                    ElementId = layoutObjectId, Value = sourceB
                }]
            }]).Single().Actions[0];
            Check(layoutObjectRule.Kind == AutomationActionKind.SetLayoutObject && layoutObjectRule.Value == sourceB
                && AutomationRules.Actions.Any(option => option.Kind == AutomationActionKind.SetLayoutObject)
                && !AutomationRules.IsCommandAction(AutomationActionKind.SetLayoutObject)
                && AutomationRules.Describe(layoutObjectRule, "Projection box").Contains(sourceB, StringComparison.Ordinal),
                "a conditional can switch a live layout object and keeps its target through normalize and describe");
            layoutObjectCatalog.Resize(2560, 1440, scaleItems: false);
            var canvasOnly = layoutObjectCatalog.FindLayout(hostLayoutId)!;
            var canvasOnlyItem = canvasOnly.Elements.Single();
            Check(canvasOnly.Width == 2560 && canvasOnly.Height == 1440
                && Math.Abs(canvasOnlyItem.X - 740) < 0.001 && Math.Abs(canvasOnlyItem.Y - 410) < 0.001
                && canvasOnlyItem.Width == 400 && canvasOnlyItem.Height == 300 && canvasOnlyItem.FontSize == 24,
                "a canvas resize with items off keeps item size and centers items with the canvas");
            layoutObjectCatalog.Resize(1920, 1080, scaleItems: true);
            var scaledItem = layoutObjectCatalog.FindLayout(hostLayoutId)!.Elements.Single();
            Check(Math.Abs(scaledItem.X - 555) < 0.001 && Math.Abs(scaledItem.Y - 307.5) < 0.001
                && Math.Abs(scaledItem.Width - 300) < 0.001 && Math.Abs(scaledItem.Height - 225) < 0.001,
                "a canvas resize with items on still scales the items with the canvas");
        }
        finally { try { if (File.Exists(layoutObjectCatalogPath)) File.Delete(layoutObjectCatalogPath); } catch { } }

        var runner = new ShowControlRunner();
        var performed = new List<string>();
        runner.Perform = cue =>
        {
            if (cue.LayoutId == "missing") return false;
            performed.Add(cue.Label);
            return true;
        };
        var rundown = new ShowRundown
        {
            Name = "Pregame",
            Cues =
            [
                new ShowRundownCue { Label = "Open", Kind = ShowRundownKind.Layout, LayoutId = "l1" },
                new ShowRundownCue { Label = "Hold", Kind = ShowRundownKind.Wait, Seconds = 5 },
                new ShowRundownCue { Label = "Skipped", Kind = ShowRundownKind.Audio, AudioCueId = "a1", Enabled = false },
                new ShowRundownCue { Label = "Close", Kind = ShowRundownKind.Moment, MomentId = "m1" },
                new ShowRundownCue { Label = "Bad", Kind = ShowRundownKind.Layout, LayoutId = "missing" }
            ]
        };
        runner.Load(rundown);
        Check(runner.StandbyCue?.Label == "Open" && runner.Go(out _) && performed.SequenceEqual(["Open"]) && runner.LiveCue?.Label == "Open",
            "show control GO performs the standby cue and advances");
        var waitStart = DateTimeOffset.Now;
        Check(runner.StandbyCue?.Label == "Hold" && runner.Go(out _) && runner.IsWaiting && performed.Count == 1,
            "a wait cue holds the rundown");
        runner.Tick(waitStart.AddSeconds(6));
        Check(!runner.IsWaiting && runner.StandbyCue?.Label == "Close",
            "a wait cue advances to the next enabled cue when its time expires");
        Check(runner.Go(out _) && performed.SequenceEqual(["Open", "Close"]), "disabled cues are skipped");
        runner.Preview(4);
        Check(!runner.Go(out var blockedMessage) && runner.LiveCue is null && blockedMessage.Contains("BLOCKED"),
            "a failed cue stays off the live line and reports BLOCKED");
        var looping = new ShowControlRunner();
        looping.Load(new ShowRundown { Loop = true, Cues = [new ShowRundownCue { Label = "One" }] });
        looping.Go(out _);
        Check(looping.StandbyCue?.Label == "One", "a looping rundown returns to its first cue");

        var gdKeyValue = GameDayBridgeRules.ParseLine("HOME=21,AWAY=14,CLOCK=12:34,PERIOD=2,SHOT=0:24,SHOTRUN=1");
        var gdCsv = GameDayBridgeRules.ParseLine("7,3,05:10,4,14,0", "csv");
        var gdJson = GameDayBridgeRules.ParseLine("{\"homeScore\":10,\"awayScore\":6,\"clock\":\"02:30\",\"shotClockSeconds\":18}", "json");
        Check(gdKeyValue is { HomeScore: 21, AwayScore: 14, Period: 2, ShotClockSeconds: 24, ShotClockRunning: true }
            && gdKeyValue.ClockSeconds == 754 && gdKeyValue.ShotClockSeconds == 24
            && gdCsv is { HomeScore: 7, AwayScore: 3, Period: 4, ShotClockSeconds: 14, ShotClockRunning: false } && gdCsv.ClockSeconds == 310
            && gdJson is { HomeScore: 10, AwayScore: 6, ShotClockSeconds: 18 } && gdJson.ClockSeconds == 150,
            "game-day bridge parses key/value, CSV and JSON scoreboard and shot clock lines");
        var gpioInput = new GameDayInput { Kind = GameDayInputKind.Gpio, Format = "gpio", GpioPin = 3, GpioAction = GameDayGpioAction.ShotClockReset24 };
        var gpioSnapshot = GameDayBridgeRules.ParseLine("GPIO 3 1", "gpio", gpioInput);
        Check(gpioSnapshot is { ShotClockSeconds: 24, ShotClockRunning: false }
            && GameDayBridgeRules.GpioPressed("GPIO 3 1", gpioInput, out var pressedAction) && pressedAction == GameDayGpioAction.ShotClockReset24
            && !GameDayBridgeRules.GpioPressed("GPIO 3 0", gpioInput, out _) && !GameDayBridgeRules.GpioPressed("GPIO 4 1", gpioInput, out _),
            "game-day bridge maps GPIO make edges on the configured pin to its action");
        var gdEngine = new GameEngine();
        gdEngine.NewGame("basketball");
        gdEngine.State.ShotClockSeconds = 24;
        gdEngine.State.ShotClockRunning = true;
        var gdReadout = GameDayBridgeRules.ScreenReadout(gdEngine.State, new TimecodeSettings(), null, DateTimeOffset.Now);
        ScoreboardTemplates.VenueTimecodeText = () => "00:01:02:03";
        var venueToken = ScoreboardTemplates.Bind("{{VENUE_TIMECODE}} / {{SHOT_CLOCK}}", gdEngine.State);
        ScoreboardTemplates.VenueTimecodeText = null;
        Check(gdReadout.Contains("TC ") && gdReadout.Contains("SHOT 24 RUN") && venueToken == "00:01:02:03 / 24",
            "venue timecode and shot clock print in screen readout and layout bindings");

        var safetyState = new VenueState();
        safetyState.Safety.LeagueProfile = "NFL";
        safetyState.Safety.Normalize();
        Check(safetyState.Safety.Checklist.Count == 4 && safetyState.Safety.Checklist.All(item => item.Title.Length > 0),
            "league profile loads its rules checklist");
        safetyState.Safety.RequireChecklist = true;
        safetyState.Channels.Add(new VenueChannel { Name = "Board A", DisplayId = stage2Catalog.ActiveDisplay.Id, Enabled = true });
        safetyState.Channels.Add(new VenueChannel { Name = "Board Off", DisplayId = stage2Catalog.ActiveDisplay.Id, Enabled = false });
        var boardCheck = VenueComplianceRules.CheckBoard(safetyState, stage2Catalog.ActiveDisplay, DateTimeOffset.Now);
        Check(!boardCheck.LiveAllowed && boardCheck.Blockers.Count == 4,
            "required unchecked league rules block a board from going live");
        foreach (var item in safetyState.Safety.Checklist) { item.Checked = true; item.CheckedAt = DateTimeOffset.Now; }
        Check(VenueComplianceRules.CheckBoard(safetyState, stage2Catalog.ActiveDisplay, DateTimeOffset.Now).LiveAllowed,
            "checking every required rule clears the board for live output");
        safetyState.Safety.LeagueProfile = "NBA";
        safetyState.Safety.Normalize();
        Check(safetyState.Safety.Checklist.Count == 4 && safetyState.Safety.Checklist[0].Id.StartsWith("nba-")
            && safetyState.Safety.Checklist.All(item => !item.Checked),
            "switching league profile replaces the checklist with that league's rules");
        safetyState.Safety.SafeFallbackLayoutId = "safe-card";
        Check(VenueComplianceRules.ApplySafeFallback(safetyState) == 1
            && safetyState.Channels[0].Offline && safetyState.Channels[0].OfflineLayoutId == "safe-card"
            && !safetyState.Channels[1].Offline
            && VenueComplianceRules.ClearSafeFallback(safetyState) == 1 && !safetyState.Channels[0].Offline,
            "safe fallback covers every enabled channel and restore clears it");
        var limits = new SponsorLimitSettings { Enabled = true, MaxSecondsPerHourPerSponsor = 60, MinGapSeconds = 20 };
        limits.Normalize();
        var now = DateTimeOffset.Now;
        var overProof = new List<VenueProof> { new() { Sponsor = "Acme", At = now.AddMinutes(-5), Seconds = 40 } };
        var gapProof = new List<VenueProof> { new() { Sponsor = "Acme", At = now.AddSeconds(-10), Seconds = 10 }, new() { Sponsor = "Acme", At = now.AddSeconds(-4), Seconds = 0 } };
        Check(!VenueComplianceRules.SponsorAllowed(limits, "Acme", overProof, now, 30).Allowed
            && VenueComplianceRules.SponsorAllowed(limits, "Acme", overProof, now, 20).Allowed
            && !VenueComplianceRules.SponsorAllowed(limits, "Acme", gapProof, now, 30).Allowed
            && VenueComplianceRules.SponsorAllowed(limits, "Other", overProof, now, 50).Allowed,
            "sponsor limits enforce the hourly cap and minimum gap and ignore held zero-second lines");
        var limitStore = new VenueStore(Path.Combine(Path.GetTempPath(), $"venue-sponsor-{Guid.NewGuid():N}.json"));
        limitStore.State.Safety.SponsorLimits = new SponsorLimitSettings { Enabled = true, MaxSecondsPerHourPerSponsor = 60, MinGapSeconds = 0 };
        var limitPlaylist = limitStore.AddPlaylist("Sponsor loop");
        limitPlaylist.Items.Add(new VenuePlaylistItem { Kind = VenueItemKind.Page, Label = "Acme spot", Sponsor = "Acme", Seconds = 30 });
        limitStore.State.Proof.Add(new VenueProof { Sponsor = "Acme", At = now.AddMinutes(-5), Seconds = 40 });
        var limitEngine = new VenueEngine(stage2Catalog, new GameEngine(), limitStore);
        limitEngine.BeginPlaylist(limitPlaylist.Id, now, "test");
        Check(limitStore.State.Proof[0].Trigger.Contains("held by sponsor limit") && limitStore.State.Proof[0].Seconds == 0,
            "the venue engine holds a sponsor item that is over its rotation limit");

        var redPrimary = new VenuePlaybackMachine { Name = "Playback A", Role = VenueMachineRole.Primary };
        var redBackup = new VenuePlaybackMachine { Name = "Playback B", Role = VenueMachineRole.Backup };
        var redState = new VenueState();
        redState.Redundancy.Machines = [redPrimary, redBackup];
        redState.Redundancy.PrimaryMachineId = redPrimary.Id;
        redState.Redundancy.BackupMachineId = redBackup.Id;
        redState.Redundancy.AutoFailover = true;
        redState.Redundancy.Normalize();
        var redChannel = new VenueChannel { Name = "Main board", DisplayId = stage2Catalog.ActiveDisplay.Id, Enabled = true };
        redState.Channels.Add(redChannel);
        redPrimary.LastHeartbeatAt = now.AddSeconds(-30);
        redBackup.LastHeartbeatAt = now;
        redPrimary.Online = true;
        redBackup.Online = true;
        Check(VenueRedundancyRules.EvaluateMachine(redPrimary, now, offlineSeconds: 10).State == VenueHealthState.Offline
            && VenueRedundancyRules.EvaluateMachine(redBackup, now, offlineSeconds: 10).State == VenueHealthState.Online,
            "redundancy health marks a stale playback machine offline and a fresh heartbeat online");
        var switched = VenueRedundancyRules.ApplyFailover(redState, now, out var failoverMessage);
        Check(switched == 1 && redState.Redundancy.ChannelActiveMachine[redChannel.Id] == redBackup.Id
            && failoverMessage.Contains("Failover"),
            "automatic failover moves a channel to the healthy backup machine");
        redState.Redundancy.AutoFailover = false;
        redState.Redundancy.ChannelActiveMachine.Clear();
        var resolved = VenueRedundancyRules.ResolveMachine(redState.Redundancy, redChannel.Id, now, out _);
        Check(resolved is not null && resolved.Id == redPrimary.Id,
            "with auto failover off the primary machine stays selected");
        var processor = new LedProcessor { Name = "Tessera", Kind = LedProcessorKind.BromptonTessera, Address = "10.0.0.5", Port = 80, LastSeenAt = now.AddSeconds(-30) };
        Check(VenueRedundancyRules.EvaluateProcessor(processor, now).State == VenueHealthState.Offline
            && VenueRedundancyRules.EvaluateProcessor(processor, now, reachable: false).State == VenueHealthState.Offline
            && VenueRedundancyRules.EvaluateProcessor(processor, now, reachable: true).State == VenueHealthState.Online,
            "processor health follows the last successful probe");
        var cacheFolder = Path.Combine(Path.GetTempPath(), $"venue-cache-{Guid.NewGuid():N}");
        var cacheMedia = Path.Combine(Path.GetTempPath(), $"venue-cache-media-{Guid.NewGuid():N}.bin");
        try
        {
            File.WriteAllText(cacheMedia, "clip");
            var cacheManifest = VenueOfflineCacheRules.Build(stage2Catalog, cacheFolder, [cacheMedia], now, copyMedia: true);
            var verified = VenueOfflineCacheRules.Verify(cacheFolder, now);
            Check(cacheManifest.LayoutCount >= 1 && cacheManifest.MediaCount == 1 && cacheManifest.Complete && verified.Complete
                && File.Exists(Path.Combine(cacheFolder, VenueOfflineCacheRules.ShowFileName))
                && File.Exists(Path.Combine(cacheFolder, "media", Path.GetFileName(cacheMedia))),
                "offline content cache writes the show document, copies media and verifies complete");
            File.Delete(Path.Combine(cacheFolder, "media", Path.GetFileName(cacheMedia)));
            Check(!VenueOfflineCacheRules.Verify(cacheFolder, now).Complete,
                "offline cache verification reports a missing cached media file");
            var missingBuild = VenueOfflineCacheRules.Build(stage2Catalog, cacheFolder, [cacheMedia + ".missing"], now, copyMedia: false);
            Check(!missingBuild.Complete && missingBuild.Files.Any(file => file.Kind == "media" && !file.Present),
                "offline cache build marks a missing source media file incomplete");
        }
        finally
        {
            try { File.Delete(cacheMedia); } catch { }
            try { if (Directory.Exists(cacheFolder)) Directory.Delete(cacheFolder, true); } catch { }
        }
    }
    finally
    {
        foreach (var path in new[] { stage2StorePath, stage2StorePath + ".bak", stage2CatalogPath,
            canvasSplPath, canvasSpdPath, canvasSpgPath, wtCatalogPath, wtVenuePath, wtVenuePath + ".bak", wtRoundTripCatalogPath })
            try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}

Stage8Tests.Run();
Stage3Tests.Run();
Stage3LeagueOpsTests.Run(Check);
Stage4Tests.Run();
Stage5Tests.Run();
