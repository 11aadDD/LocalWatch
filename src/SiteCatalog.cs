using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LocalWatch.Site {
    using Map=Dictionary<string,object>;

    internal static class Json {
        public static JavaScriptSerializer Codec() { return new JavaScriptSerializer{MaxJsonLength=16777216,RecursionLimit=64}; }
        public static string Pack(object v) { return Codec().Serialize(v); }
        public static Map Parse(string s) {
            var obj=Codec().DeserializeObject(s) as Map;
            if(obj==null) throw new FormatException("应为 JSON 对象");
            return obj;
        }
        public static object Get(Map m,string key) { object v; return m!=null && m.TryGetValue(key,out v)?v:null; }
        public static string Str(Map m,string key) { return Convert.ToString(Get(m,key),System.Globalization.CultureInfo.InvariantCulture)??""; }
        public static void Save(string path,object data) {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllText(temp,Pack(data),new UTF8Encoding(false));
                if(File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
            } finally { if(File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal sealed class SiteProblem : Exception {
        public readonly string Code;
        public SiteProblem(string text,string code="INVALID_INPUT") : base(text) { Code=code; }
    }
    internal sealed class Verification : Exception {}

    internal sealed class Options {
        public string baseHost {get;set;}
        public string source {get;set;}
        public string courseId {get;set;}
        public string clazzId {get;set;}
        public string cpi {get;set;}
        public string enc {get;set;}
        public string coursePath {get;set;}
        public string cardsPath {get;set;}
        public string studyPath {get;set;}
        public string chapterPattern {get;set;}
        public string leftPattern {get;set;}
        public int pollSeconds {get;set;}
        public int loadSeconds {get;set;}
        public int timeoutMinutes {get;set;}
        public int retries {get;set;}
        public int maxPages {get;set;}
        public int maxConsecutiveErrors {get;set;}
        public int verificationMinutes {get;set;}

        public static string Example() {
            return "{\n  \"baseHost\": \"mooc1.chaoxing.com\",\n  \"source\": \"files\",\n  \"courseId\": \"\",\n  \"clazzId\": \"\",\n  \"cpi\": \"\",\n  \"enc\": \"\",\n  \"coursePath\": \"/mooc-ans/mycourse/studentcourse\",\n  \"cardsPath\": \"/mooc-ans/knowledge/cards\",\n  \"studyPath\": \"/mooc-ans/mycourse/studentstudy\",\n  \"chapterPattern\": \"(?is)<a\\\\b(?=[^>]*\\\\b(?:chapterid|knowledgeid)\\\\s*=\\\\s*[\\\"']?(?<id>\\\\d+))[^>]*>(?<body>.*?)</a\\\\s*>\",\n  \"leftPattern\": \"(?is)\\\\*(?<left>\\\\d+)\\\\*|<(?:span|em|i|b)\\\\b[^>]*>\\\\s*(?<left>\\\\d+)\\\\s*</(?:span|em|i|b)\\\\s*>\",\n  \"pollSeconds\": 3,\n  \"loadSeconds\": 25,\n  \"timeoutMinutes\": 60,\n  \"retries\": 6,\n  \"maxPages\": 100,\n  \"maxConsecutiveErrors\": 3,\n  \"verificationMinutes\": 30\n}";
        }
        static void Check(bool b,string field) { if(!b) throw new SiteProblem("配置无效 · "+field); }
        public static bool Numeric(string v) { return v!=null && Regex.IsMatch(v,@"\A[0-9]{1,32}\z"); }
        public static Regex Pattern(string pattern) {
            return new Regex(pattern,RegexOptions.CultureInvariant|RegexOptions.IgnoreCase|RegexOptions.Singleline,TimeSpan.FromMilliseconds(350));
        }
        public static Options Parse(string json) {
            Check(json.Length<=32768,"配置长度");
            var m=Json.Parse(json);
            if(!m.ContainsKey("enc")) m["enc"]="";
            var opts=new Options();
            var properties=typeof(Options).GetProperties();
            Check(m.Count==properties.Length,"字段数量");
            foreach(var p in properties) {
                var v=Json.Get(m,p.Name);
                Check(v!=null && v.GetType()==p.PropertyType,p.Name);
                p.SetValue(opts,v,null);
            }
            opts.Validate();
            return opts;
        }
        public void Validate() {
            var opts=this;
            foreach(var p in typeof(Options).GetProperties())
                Check(p.GetValue(this,null)!=null,p.Name);
            Check(opts.source=="files" || opts.source=="public","source");
            Check(Uri.CheckHostName(opts.baseHost)==UriHostNameType.Dns && opts.baseHost.Contains(".") &&
                  Regex.IsMatch(opts.baseHost,@"\A[A-Za-z0-9.-]{3,253}\z"),"baseHost");
            foreach(string path in new[]{opts.coursePath,opts.cardsPath,opts.studyPath})
                Check(Regex.IsMatch(path,@"\A/[A-Za-z0-9_/-]{1,250}\z") && !path.Contains("//"),"路径");
            foreach(string id in new[]{opts.courseId,opts.clazzId,opts.cpi}) Check(id=="" || Numeric(id),"课程标识");
            Check(opts.enc=="" || Regex.IsMatch(opts.enc,@"\A[0-9a-fA-F]{1,64}\z"),"enc");
            if(opts.source=="public") Check(Numeric(opts.courseId) && Numeric(opts.clazzId),"公开清单需要 courseId 和 clazzId");
            Check(opts.pollSeconds>=2 && opts.pollSeconds<=5,"pollSeconds");
            Check(opts.loadSeconds>=5 && opts.loadSeconds<=180,"loadSeconds");
            Check(opts.timeoutMinutes>=1 && opts.timeoutMinutes<=60,"timeoutMinutes");
            Check(opts.retries>=0 && opts.retries<=6,"retries");
            Check(opts.maxPages>=1 && opts.maxPages<=1000,"maxPages");
            Check(opts.maxConsecutiveErrors>=1 && opts.maxConsecutiveErrors<=50,"maxConsecutiveErrors");
            Check(opts.verificationMinutes>=1 && opts.verificationMinutes<=30,"verificationMinutes");
            Check(opts.chapterPattern.Length<=2048 && opts.leftPattern.Length<=2048,"正则长度");
            var names=Pattern(opts.chapterPattern).GetGroupNames();
            Check(names.Contains("id") && names.Contains("body") && Pattern(opts.leftPattern).GetGroupNames().Contains("left"),"正则捕获组");
        }
        public Uri Page(string path,string tail) {
            return new Uri("https://"+baseHost+path+"?"+tail);
        }
        public Uri Course() {
            if(!Numeric(courseId) || !Numeric(clazzId)) throw new SiteProblem("公开清单需指定 courseId 和 clazzId");
            return Page(coursePath,"courseId="+courseId+"&clazzid="+clazzId+"&ut=s&fromMiddle=1"+Cpi());
        }
        string Cpi() { return cpi==""?"":"&cpi="+cpi; }
        public Uri Cards(string chapter,int page) {
            return Page(cardsPath,"clazzid="+clazzId+"&courseid="+courseId+"&knowledgeid="+chapter+"&num="+page+"&ut=s&mooc2=0"+Cpi());
        }
        public Uri Study(string chapter) {
            return Page(studyPath,"chapterId="+chapter+"&courseId="+courseId+"&clazzid="+clazzId+Cpi()+(String.IsNullOrEmpty(enc)?"":"&enc="+enc));
        }
        public bool IsStudy(string raw,string chapter) {
            Uri u;
            if(!Uri.TryCreate(raw,UriKind.Absolute,out u) || u.Scheme!="https" || !u.IsDefaultPort ||
                !String.Equals(u.Host,baseHost,StringComparison.OrdinalIgnoreCase) || u.AbsolutePath!=studyPath) return false;
            var q=System.Web.HttpUtility.ParseQueryString(u.Query);
            return q["chapterId"]==chapter && (q["courseId"]==null || q["courseId"]==courseId) &&
                (q["clazzid"]==null || q["clazzid"]==clazzId);
        }
    }

    internal sealed class Chapter {
        public string Id,Name;
        public int Left;
    }
    internal sealed class Card {
        public string Kind,Name,Job,Id;
        public Chapter Chapter;
        public int Page;
        public string Key() { return Kind+"|"+Job+"|"+Id+"|"+Name; }
    }

    internal static class Catalog {
        static readonly Regex Tags=Options.Pattern(@"<[^>]{0,65536}>");
        static readonly Regex Inputs=Options.Pattern(@"<input\b(?:[^>""']|""[^""]*""|'[^']*')*>");
        static readonly Regex Modules=Options.Pattern(@"<[a-z][\w:-]*\b(?:[^>""']|""[^""]*""|'[^']*')*>");
        static readonly Regex Attr=Options.Pattern(@"\s(?<key>[\w:-]+)\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+))");
        static Dictionary<string,string> Attributes(string text) {
            var m=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(Match a in Attr.Matches(text)) m[a.Groups["key"].Value]=WebUtility.HtmlDecode(a.Groups["v"].Value);
            return m;
        }
        public static bool Blocked(string s) {
            return s!=null && (s.IndexOf("processVerify",StringComparison.OrdinalIgnoreCase)>=0 || s.Contains("【9010】") || s.IndexOf("antispider",StringComparison.OrdinalIgnoreCase)>=0);
        }
        public static void Guard(string text) {
            if(Blocked(text) || Blocked(WebUtility.HtmlDecode(text))) throw new Verification();
            if(Regex.IsMatch(text,@"(?i)<input\b[^>]*\btype\s*=\s*['""]?password\b",RegexOptions.None,TimeSpan.FromMilliseconds(200)))
                throw new SiteProblem("清单要求登录，已停止。请使用有权导出的本地 HTML。","LOGIN");
        }
        static string Plain(string value) {
            return Regex.Replace(WebUtility.HtmlDecode(Tags.Replace(value," "))??"",@"\s+"," ").Trim();
        }
        public static List<Chapter> Chapters(Options o,string html) {
            Guard(html);
            var ids=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(Match tag in Inputs.Matches(html)) {
                var attr=Attributes(tag.Value);
                string k,v;
                if((attr.TryGetValue("name",out k) || attr.TryGetValue("id",out k)) &&
                   (k.Equals("courseId",StringComparison.OrdinalIgnoreCase) || k.Equals("clazzId",StringComparison.OrdinalIgnoreCase) ||
                    k.Equals("cpi",StringComparison.OrdinalIgnoreCase)) && attr.TryGetValue("value",out v) && Options.Numeric(v)) ids[k]=v;
            }
            Func<string,string,string> read=(k,provided)=>{
                string found;
                if(ids.TryGetValue(k,out found)) {
                    if(provided!="" && provided!=found) throw new SiteProblem("清单与配置标识不同 · "+k);
                    return found;
                }
                if(provided!="") return provided;
                var m=Options.Pattern(@"(?:[?&]|\b)"+k+@"[""']?\s*[:=]\s*['""]?([0-9]{1,32})\b").Match(html);
                return m.Success?m.Groups[1].Value:"";
            };
            o.courseId=read("courseId",o.courseId); o.clazzId=read("clazzId",o.clazzId); o.cpi=read("cpi",o.cpi);
            if(!Options.Numeric(o.courseId) || !Options.Numeric(o.clazzId)) throw new SiteProblem("无法确定课程和班级，请配置数字标识");
            var index=new Dictionary<string,Chapter>();
            var all=new List<Chapter>();
            var left=Options.Pattern(o.leftPattern);
            foreach(Match a in Options.Pattern(o.chapterPattern).Matches(html)) {
                string id=a.Groups["id"].Value, body=a.Groups["body"].Value;
                if(!Options.Numeric(id)) continue;
                var match=left.Match(body);
                int n=0;
                if(match.Success && (!Int32.TryParse(match.Groups["left"].Value,out n) || n<0)) throw new SiteProblem("剩余数格式无效");
                string name=Plain(left.Replace(body," "));
                Chapter ch;
                if(!index.TryGetValue(id,out ch)) {
                    ch=new Chapter{Id=id,Name=name,Left=n}; index.Add(id,ch); all.Add(ch);
                } else if(n>ch.Left) { ch.Left=n; ch.Name=name; }
            }
            if(all.Count==0) throw new SiteProblem("没有识别到章节，请核对清单与章节正则");
            return all.Where(x=>x.Left>0).ToList();
        }
        public static List<Card> Cards(Chapter ch,int num,string html) {
            Guard(html);
            var result=new List<Card>();
            foreach(Match tag in Modules.Matches(html)) {
                var attr=Attributes(tag.Value);
                string kind,raw;
                if(!attr.TryGetValue("module",out kind)) {
                    string cls;
                    if(!attr.TryGetValue("class",out cls)) continue;
                    if(cls.IndexOf("insertvideo",StringComparison.OrdinalIgnoreCase)>=0) kind="insertvideo";
                    else if(cls.IndexOf("insertdoc",StringComparison.OrdinalIgnoreCase)>=0) kind="insertdoc";
                    else continue;
                }
                kind=kind.Trim().ToLowerInvariant();
                if(!Regex.IsMatch(kind,@"\A[a-z0-9_.:-]{1,80}\z")) kind="unknown";
                Map data=null;
                if(attr.TryGetValue("data",out raw)) {
                    try { data=Json.Parse(raw); }
                    catch(ArgumentException) { }
                    catch(FormatException) { }
                    catch(InvalidOperationException) { }
                }
                var c=new Card {Kind=kind,Chapter=ch,Page=num,Name=Json.Str(data,"name"),Job=Json.Str(data,"jobid"),
                    Id=Json.Str(data,"objectid").ToLowerInvariant()};
                if(kind=="insertvideo" && !Regex.IsMatch(c.Id,@"\A[a-f0-9]{32}\z")) throw new SiteProblem("视频任务的 data 或 objectid 无效 · 章节 "+ch.Id+" 页 "+num);
                result.Add(c);
            }
            return result;
        }
        public static async Task<List<Card>> Plan(Options o,Func<string,int,Task<string>> fetch,Action<string> log,CancellationToken token,CourseCounts counts=null) {
            var chapters=Chapters(o,await fetch(null,0));
            var plan=new List<Card>();
            var videoIds=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var ch in chapters) {
                var seen=new HashSet<string>();
                bool complete=false;
                for(int i=0;i<o.maxPages;i++) {
                    token.ThrowIfCancellationRequested();
                    var items=Cards(ch,i,await fetch(ch.Id,i));
                    int fresh=0;
                    foreach(var item in items) {
                        if(!seen.Add(item.Key())) continue;
                        fresh++;
                        if(item.Kind!="insertvideo") { if(counts!=null)counts.Add(item.Kind); log("跳过 "+item.Kind+" · 章节 "+ch.Id+" 页 "+i); continue; }
                        if(videoIds.Add(item.Id)) plan.Add(item);
                        else log("跳过重复视频 · "+item.Id);
                    }
                    if(fresh==0) { complete=true; break; }
                }
                if(!complete) throw new SiteProblem("达到分页上限，清单尚未确认完整 · "+ch.Id);
            }
            return plan;
        }
    }

    // Unauthenticated catalog transport only. No profile, credentials, cookies or redirects.
    internal sealed class CatalogSource : IDisposable {
        readonly Options o;
        readonly string dir;
        readonly HttpClient client;
        const int Limit=8388608;
        public CatalogSource(Options options,string path) {
            o=options; dir=path;
            if(o.source=="public") client=new HttpClient(new HttpClientHandler {
                UseCookies=false,UseDefaultCredentials=false,AllowAutoRedirect=false,AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate
            }) {Timeout=TimeSpan.FromSeconds(25),MaxResponseContentBufferSize=Limit};
        }
        public void Dispose() { if(client!=null) client.Dispose(); }
        public async Task<string> Read(string id,int n,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if(o.source=="files") {
                string name=id==null?"studentcourse.html":"cards-"+id+"-"+n+".html";
                var file=new FileInfo(Path.Combine(dir,name));
                if(!file.Exists || file.Length>Limit) throw new SiteProblem("缺少文件或超过 8 MiB · "+name,"CATALOG_FILE");
                return await Task.Run(()=>File.ReadAllText(file.FullName,new UTF8Encoding(false,true)),token);
            }
            Uri url=id==null?o.Course():o.Cards(id,n);
            await Task.Delay(450,token);
            using(var response=await client.GetAsync(url,token)) {
                string text=await response.Content.ReadAsStringAsync();
                if(Catalog.Blocked(text) || Catalog.Blocked(Convert.ToString(response.Headers.Location)) ||
                    (int)response.StatusCode==429) throw new Verification();
                if(!response.IsSuccessStatusCode) throw new SiteProblem("清单请求未获允许或发生跳转 · HTTP "+(int)response.StatusCode,"NETWORK");
                return text;
            }
        }
    }
}
