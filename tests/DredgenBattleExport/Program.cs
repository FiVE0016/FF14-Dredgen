using System.IO.Compression;
using System.Text.Json;
using LocalToolkit;

int checks=0;
void Check(bool ok,string label)
{
    if(!ok) throw new InvalidDataException(label);
    ++checks;
}
string root=Path.Combine(args[0],"fixture-"+Guid.NewGuid().ToString("N"));
string directory=Path.Combine(root,"Journal");
Directory.CreateDirectory(directory);
var first=Guid.NewGuid().ToString("N");
var second=Guid.NewGuid().ToString("N");
var open=Guid.NewGuid().ToString("N");
const long zero=1798719681579;
const string marker="PrivateNameXYZ";
JournalRow Row(string trip,int offset,string action,string text,string owner="Dredgen")=>
    new(zero+offset,owner,trip,555555,"AABBCCDDEEFF",action,text,false,9988,
        new(991.125f,228.5f,663.5f),new(771.25f,995.5f,413.25f),"secretTape",marker);
string Page(params JournalRow[] rows)
{
    var path=Path.Combine(directory,"journey-"+Guid.NewGuid().ToString("N")+".jgz");
    using var gz=new GZipStream(File.Create(path),CompressionLevel.Fastest);
    JsonSerializer.Serialize(gz,rows,new JsonSerializerOptions{IncludeFields=true});
    return path;
}
Page(Row(first,0,"现场","职业 31，体力 61000/64000，盾 10%，自动，战斗，敌友 6/4，锁定 2"),
    Row(first,0,"PvP 对局","区域 1357，职业 31"),
    Row(first,2,"技能确认","技能 31415，命中 7，伤害效果 420，"+marker),
    Row(first,8,marker,"123456789012345678"),
    Row(first,10,"面板操作",Path.Combine(root,"Users",marker,"host")),
    Row(first,12,"技能确认","技能 1234567890，目标 1029384756"),
    Row(first,15,"本人伤害效果","承受 102（2 次，末次技能 31415），造成 323（1 次，末次技能 31415）"));
var endPage=Page(Row(first,16,"技能确认","命中 631","Sparrow"),
    Row(first,2001,"对局完成","尝试 4，倒地 1"),
    Row(first,2001,"本场技能统计","技能 31415，尝试 4，编号确认 2，本地未受理 1，游戏拒绝 0，未确认 1，命中 2，总伤害 325"),
    Row(second,2002,"狼狱单挑","区域 1357，职业 31"),
    Row(second,2003,"技能确认","命中 632"),
    Row(second,3001,"单挑结束","倒地 6"),
    Row(open,3100,"PvP 对局","区域 1357，职业 31"));
File.WriteAllText(Path.Combine(directory,"journey-"+Guid.NewGuid().ToString("N")+".jgz"),"bad");
var index=BattleArchive.Scan(root);
Check(index.Unreadable==1 && index.Partial==1,"corrupt and unclosed sessions");
Check(index.Battles.Length==2 && index.Battles[0].Trip==second,"sort by actual match start");
var choice=index.Battles.Single(b=>b.Trip==first);
Check(choice.Pages.Length==2 && choice.Count==9,"span pages, exclude other owner");
BattleArchive.Labels Terms(BattleArchive.Choice b)=>new("练习场",b.Jobs.ToDictionary(x=>x,_=>"示例职业"),
    b.Skills.ToDictionary(x=>x,_=>"示例技能"));
string Inspect(string path,string trip,out int count)
{
    Check(Path.GetFileName(path).Length==22 && !path.Contains(trip),"neutral archive name");
    using var zip=ZipFile.OpenRead(path);
    Check(zip.Entries.Select(e=>e.FullName).SequenceEqual(["summary.txt","timeline.json"]),"only allowed members");
    Check(zip.Entries.All(e=>e.LastWriteTime.Year==2000),"neutral member timestamps");
    string Read(string name) { using var reader=new StreamReader(zip.GetEntry(name)!.Open());return reader.ReadToEnd(); }
    string json=Read("timeline.json"), all=Read("summary.txt")+json;
    using var doc=JsonDocument.Parse(json);
    var events=doc.RootElement.GetProperty("Events");
    count=events.GetArrayLength();
    Check(events[0].GetProperty("ElapsedMs").GetInt32()==0,"relative time");
    Check(events[0].GetProperty("Type").GetString()==doc.RootElement.GetProperty("Battle").GetString() &&
          events[count-1].GetProperty("Type").GetString()==doc.RootElement.GetProperty("Result").GetString(),
          "opening and settlement stay at the edges when timestamps tie");
    foreach(var s in new[]{trip,"\"At\"","\"Owner\"","\"Key\"","\"Trip\"","\"Here\"","\"Target\"","\"Tape\"","\"Zone\"",
        "AABBCCDDEEFF","secretTape","1234567890","1029384756","991.125","771.25","1798719681579",marker,"Users",second})
        Check(!all.Contains(s),"disallowed field or identifier");
    Console.WriteLine($"events={count} reduced={doc.RootElement.GetProperty("Omitted").GetInt32()}");
    return all;
}
var content=Inspect(BattleArchive.Write(root,choice,Terms(choice)),first,out int exported);
Check(exported==8 && !content.Contains("命中 631") && !content.Contains("命中 632"),"single match only");
Check(content.Contains("示例技能") && content.Contains("总伤害 325") && content.Contains("命中 7") &&
      !content.Contains("31415") && !content.Contains("1357"),"public labels not row identifiers");
Check(content.Contains("承受 102") && content.Contains("造成 323") && content.Contains("敌友 6/4"),"local damage and frame");
File.Delete(endPage);
try { BattleArchive.Write(root,choice,Terms(choice)); throw new Exception("stale selection exported"); }
catch(FileNotFoundException) { Check(Directory.GetFiles(Path.Combine(root,"Exports")).Length==1,"no partial archive"); }
if(args.Length>1)
{
    var actual=BattleArchive.Scan(args[1]);
    foreach(var match in actual.Battles.Take(2))
    {
        var path=BattleArchive.Write(root,match,Terms(match));
        Inspect(path,match.Trip,out int size);
        Check(size>1 && size<=match.Count,"bounded real timeline");
        File.Delete(path);
    }
}
Console.WriteLine($"PASS {checks}");
