using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LocalWatch.Site {
    internal enum HomeMode { Welcome, Choose, Recent, Interrupted }
    internal enum IdentityState { SignedOut, Checking, Unconfirmed, UserConfirmed }
    internal enum ActivityState { Idle, Loading, Ready, Running, Paused, Verify, Stopping, Finished }
    internal sealed class CourseCounts {
        public int Documents,Exercises,Other;
        public void Add(string kind) {
            switch(kind.ToLowerInvariant()){
                case "insertdoc":Documents++;break;
                case "work": case "quiz":case "test":case "insertwork":case "exam": Exercises++;break;
                default:Other++;break;
            }
        }
    }
    internal sealed class Course {
        public string Name, Path, Key;
        public string Caption;
        public bool Online;
        public string CourseId,ClazzId,Cpi;
        public Course(string key,string name,string caption,string path) {
            Key=key;Name=name;Caption=caption;Path=path;
        }
    }
    internal interface ICourseSource {
        Task<List<Course>> List(CancellationToken token);
    }
    internal sealed class FileCourses:ICourseSource {
        readonly string root;
        public FileCourses(string path){root=path;}
        public static void Local(string path) {
            if(String.IsNullOrWhiteSpace(path)||!Path.IsPathRooted(path)||path.StartsWith(@"\\")||
              new DriveInfo(Path.GetPathRoot(path)).DriveType==DriveType.Network)
                throw new SiteProblem("请选择这台电脑上的课程文件夹。");
        }
        static bool ContainsCourse(string dir){
            return (File.GetAttributes(dir)&FileAttributes.ReparsePoint)==0 &&
                File.Exists(Path.Combine(dir,"studentcourse.html"));
        }
        public Task<List<Course>> List(CancellationToken token) {
            return Task.Run(()=>{
                Local(root);
                var items=new List<Course>();
                var paths=ContainsCourse(root)?new[]{root}:Directory.EnumerateDirectories(root);
                foreach(var path in paths){
                    token.ThrowIfCancellationRequested();
                    if(!ContainsCourse(path))continue;
                    items.Add(new Course("local",new DirectoryInfo(path).Name,"来自本机",path));
                }
                return items.OrderBy(x=>x.Name).ToList();
            },token);
        }
    }
    // A profile is a local workspace, never a claim about a platform account.
    internal sealed class CourseSpace {
        readonly string root;
        string active;
        public string Id {get;private set;}
        public string Browser {get{return Path.Combine(active,"browser");}}
        public string Marker {get{return Path.Combine(active,"running.lock");}}
        public bool Interrupted {get{return File.Exists(Marker);}}
        public string RecentFile {get{return Path.Combine(active,"recent.json");}}
        // 登录确认记录（重启后靠它恢复「本人已确认登录」，12 小时有效，跟会话 cookie 持久化的 12 小时对齐）。
        public string ConfirmFile {get{return Path.Combine(active,"identity-confirm.json");}}
        public string ClassFolder(Options o) {
            if(!Options.Numeric(o.clazzId))throw new SiteProblem("缺少班级信息。");
            return Path.Combine(active,"class-"+o.clazzId);
        }
        public CourseSpace(string folder) {
            root=folder;
            string current=Path.Combine(root,"workspace-id");
            Guid id;
            if(!File.Exists(current)||!Guid.TryParseExact(File.ReadAllText(current),"N",out id))Rotate();
            else Set(id.ToString("N"));
        }
        void Set(string id) {
            var directory=Path.Combine(root,"profiles",id);
            Directory.CreateDirectory(directory);
            if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)throw new IOException("Invalid profile");
            active=directory;Id=id;
        }
        public void Rotate() {
            string id=Guid.NewGuid().ToString("N");
            string file=Path.Combine(root,"workspace-id"),temp=Path.Combine(root,id+".tmp");
            File.WriteAllText(temp,id);
            if(File.Exists(file))File.Replace(temp,file,null);else File.Move(temp,file);
            Set(id);
        }
        public void ResetCurrent() {
            // Only remove known files in the current local workspace after explicit confirmation.
            foreach(var dir in Directory.EnumerateDirectories(active,"class-*")) {
                var name=Path.GetFileName(dir);
                if(!name.StartsWith("class-") || !Options.Numeric(name.Substring(6))) continue;
                if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0) throw new IOException("Invalid class directory");
                File.Delete(Path.Combine(dir,"video-done.json"));
            }
            File.Delete(RecentFile);File.Delete(Marker);
            Rotate();
        }
        public void Start(string run,Course course) {
            Json.Save(Marker,new {runId=run,startedAt=DateTimeOffset.Now.ToString("o")});
            if(course==null){ File.Delete(RecentFile);return; }
            Json.Save(RecentFile,new {key=course.Key,path=course.Path,name=course.Name});
        }
        public void End(string run) {
            if(Interrupted && Json.Str(Json.Parse(File.ReadAllText(Marker)),"runId")==run)File.Delete(Marker);
        }
        public Course Recent(bool allowPersonal) {
            try {
                if(!File.Exists(RecentFile))return null;
                var obj=Json.Parse(File.ReadAllText(RecentFile));
                string key=Json.Str(obj,"key");
                if(!allowPersonal || key!="local")return null;
                string path=Json.Str(obj,"path");FileCourses.Local(path);
                return new Course("local",Json.Str(obj,"name"),"来自本机",path);
            } catch(Exception){return null;}
        }
    }
}
