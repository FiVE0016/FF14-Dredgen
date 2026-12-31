using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalToolkit;

// The index is local only. It is never the object serialized into the ZIP.
internal static partial class BattleArchive
{
    internal sealed record Choice(string Trip,long Start,long End,string Kind,string Result,
        uint Zone,uint Job,int Count,FileInfo[] Pages,uint[] Skills,uint[] Jobs);
    internal sealed record Index(Choice[] Battles,int Unreadable,int Partial);
    internal sealed record Labels(string Map,Dictionary<uint,string> Jobs,Dictionary<uint,string> Skills);
    private sealed record Event(int ElapsedMs,string Type,string Source,string Detail,bool Warning);
    private sealed record Timeline(int Format,string Battle,string Map,string Job,string Result,
        int DurationMs,int Omitted,Event[] Events);

    private sealed class Session
    {
        internal readonly List<FileInfo> Pages=[];
        internal readonly HashSet<uint> Skills=[], Jobs=[];
        internal int Count,Starts,Ends;
        internal JournalRow? Begin,End;
        internal void Add(FileInfo file,JournalRow row)
        {
            if(Pages.Count==0 || Pages[^1]!=file) Pages.Add(file);
            Count++;
            if(row.Action is "PvP 对局" or "狼狱单挑") { Begin=row; Starts++; }
            if(row.Action is "对局完成" or "单挑结束" or "离开战场" or "退出登录" or "插件卸载")
            { End=row; Ends++; }
            if(row.Detail is not {Length:>0 and <=220} text) return;
            foreach(Match match in Lookup.Matches(text))
                if(uint.TryParse(match.Groups[2].Value,out var number))
                {
                    if(match.Groups[1].Value=="职业" && number is >0 and <100) Jobs.Add(number);
                    else if(number is >0 and <100000 && Skills.Count<512) Skills.Add(number);
                }
        }
        internal Choice? Build(string trip)
        {
            if(Starts!=1 || Ends!=1 || Begin is not {Detail:not null} first || End is not {} last ||
               first.At is <1 or >253402300799999 || last.At<first.At || last.At-first.At>86400000) return null;
            var start=Opening.Match(first.Detail);
            if(!start.Success) return null;
            uint zone=uint.Parse(start.Groups[1].Value,CultureInfo.InvariantCulture);
            uint job=uint.Parse(start.Groups[2].Value,CultureInfo.InvariantCulture);
            Jobs.Add(job);
            return new(trip,first.At,last.At,first.Action,last.Action,zone,job,Count,
                Pages.ToArray(),Skills.ToArray(),Jobs.ToArray());
        }
    }

    private static readonly Regex Opening=new(@"\A区域 ([0-9]{1,5})，职业 ([0-9]{1,2})\z",RegexOptions.CultureInvariant);
    private static readonly Regex Lookup=new(@"(技能|职业) ([0-9]{1,5})(?![0-9])",RegexOptions.CultureInvariant);
    private static JournalRow[] ReadPage(FileInfo page)
    {
        if((File.GetAttributes(page.FullName)&FileAttributes.ReparsePoint)!=0) throw new InvalidDataException();
        var items=JourneyJournal.Read<JournalRow[]>(page);
        if(items==null || items.Length>1200) throw new InvalidDataException();
        return items;
    }

    internal static Index Scan(string directory)
    {
        var folder=Path.Combine(directory,"Journal");
        if(!Directory.Exists(folder)) return new([],0,0);
        var sessions=new Dictionary<string,Session>(StringComparer.Ordinal);
        int unreadable=0;
        foreach(var file in JourneyJournal.Files(folder).Take(64))
        {
            JournalRow[] items;
            try { items=ReadPage(file); }
            catch(Exception ex) when(ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            { unreadable++;continue; }
            foreach(var row in items)
            {
                if(row is not {Owner:"Dredgen"} || !Guid.TryParseExact(row.Trip,"N",out _)) continue;
                if(!sessions.TryGetValue(row.Trip,out var session)) sessions.Add(row.Trip,session=new());
                session.Add(file,row);
            }
        }
        var list=sessions.Select(pair=>pair.Value.Build(pair.Key)).OfType<Choice>()
            .OrderByDescending(item=>item.Start).ToArray();
        return new(list,unreadable,sessions.Values.Count(x=>x.Starts>0 || x.Ends>0)-list.Length);
    }

    // Pages can hold the end of one match and the start of the next.
    // Reopen just the selected pages and reject a stale or ambiguous index.
    internal static string Write(string directory,Choice match,Labels names)
    {
        var rows=match.Pages.SelectMany(ReadPage)
            .Where(r=>r is {Owner:"Dredgen"} && r.Trip==match.Trip)
            .OrderBy(r=>r.At).ThenBy(r=>r.Action==match.Kind?-1:r.Action==match.Result?1:0).ToArray();
        if(rows.Length!=match.Count || rows.Length<2 || rows[0].At!=match.Start ||
            rows[^1].At!=match.End || rows[0].Action!=match.Kind || rows[^1].Action!=match.Result ||
            rows.Count(r=>r.Action is "PvP 对局" or "狼狱单挑")!=1 ||
            rows.Count(r=>r.Action is "对局完成" or "单挑结束" or "离开战场" or "退出登录" or "插件卸载")!=1)
            throw new InvalidDataException("所选对局的记录已变化，请刷新后重新选择。");

        var events=new List<Event>();
        var skills=new List<string>();
        int omissions=0;
        foreach(var row in rows)
        {
            if(!KnownEvents.Contains(row.Action)) { omissions++;continue; }
            var detail=Details(row,names,out bool omitted);
            if(omitted) omissions++;
            if(row.Action=="本场技能统计" && !omitted) skills.Add(detail);
            events.Add(new(checked((int)(row.At-match.Start)),row.Action,Source(row.Source),detail,row.Fault));
        }
        var timeline=new Timeline(1,match.Kind,names.Map,names.Jobs.GetValueOrDefault(match.Job,"未知职业"),
            match.Result,(int)(match.End-match.Start),omissions,events.ToArray());
        var summary=new StringBuilder()
            .AppendLine("DREDGEN · 单场战斗记录")
            .AppendLine($"{timeline.Battle} · {timeline.Map} · {timeline.Job} · {timeline.Result}")
            .AppendLine($"时长 {TimeSpan.FromMilliseconds(timeline.DurationMs):hh\\:mm\\:ss}，导出 {events.Count} 条事件。")
            .AppendLine(events[^1].Detail)
            .AppendLine().AppendLine("自动操作统计");
        if(skills.Count==0) summary.AppendLine("此记录没有逐技能结算表，详见时间线。");
        foreach(string skill in skills) summary.AppendLine(skill);
        summary.AppendLine().AppendLine("timeline.json 以开场为零点，ElapsedMs 表示经过的毫秒数。")
            .AppendLine("仅含本机可见的抽样与汇总。伤害效果不代表实际扣血。中途换区、退出或重载可能截断对局。")
            .AppendLine($"已忽略 {omissions} 条无法识别的事件或详情。未附角色、账号、服务器、坐标、实际时间和原始日志。");

        var folder=Path.Combine(directory,"Exports");
        Directory.CreateDirectory(folder);
        if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0) throw new InvalidDataException();
        string file=Path.Combine(folder,"DREDGEN-"+Guid.NewGuid().ToString("N")[..10]+".zip");
        string temp=file+".tmp";
        using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            try
            {
                using var archive=new ZipArchive(stream,ZipArchiveMode.Create,true);
                void Add(string name,string content)
                {
                    var entry=archive.CreateEntry(name,CompressionLevel.Optimal);
                    entry.LastWriteTime=new DateTimeOffset(2000,1,1,0,0,0,TimeSpan.Zero);
                    using var writer=new StreamWriter(entry.Open(),new UTF8Encoding(false));
                    writer.Write(content);
                }
                Add("summary.txt",summary.ToString());
                Add("timeline.json",JsonSerializer.Serialize(timeline,Json));
            }
            catch { stream.Dispose(); File.Delete(temp); throw; }
        }
        try { File.Move(temp,file); }
        finally { if(File.Exists(temp)) File.Delete(temp); }
        return file;
    }

    private static readonly JsonSerializerOptions Json=new()
        {WriteIndented=true,Encoder=JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)};
}
