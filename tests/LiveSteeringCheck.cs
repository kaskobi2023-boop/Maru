using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Maru
{
    // Opt-in. No real user workspace, shell, or desktop actions. Send a correction as
    // the initial real model response starts arriving but before executing any plan.
    internal static class LiveSteeringCheck
    {
        internal static int Run()
        {
            string temp = null;
            try {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaruLocal");
                if (!File.Exists(Path.Combine(path, "account.dat"))) throw new InvalidOperationException("No existing Maru login");
                using (var profile = new Profile(path))
                using (var service = new Service())
                using (var ct = new CancellationTokenSource(TimeSpan.FromSeconds(115))) {
                    var account = profile.Data.SelectedAccount();
                    if (account == null || !account.Enabled) throw new InvalidOperationException("No active Maru login");
                    var login = new Login(service, profile);
                    var list = login.Models(account, ct.Token).GetAwaiter().GetResult();
                    var model = list.FirstOrDefault(m=>m.Id == account.Model) ?? list.First();
                    string access = login.Access(account, ct.Token).GetAwaiter().GetResult();
                    temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "MaruSteer-" + Guid.NewGuid().ToString("N"))).FullName;
                    var workspace = new Workspace(temp, null, r=> !r.IsCommand && (Path.GetFileName(r.Path) == "original.txt" ||
                        Path.GetFileName(r.Path) == "corrected.txt"), s=>{});
                    var record = ChatRecord.New("fixture",temp,"steering");
                    var agent = new Agent(service,workspace,(k,v)=>{},record);
                    var steer = new TurnSteering();
                    string code = "MARU-" + Guid.NewGuid().ToString("N").Substring(0,8);
                    const string first = "파일 도구만 사용하세요. original.txt를 새로 만들어 'original'만 적고 완료 여부를 알려 주세요.";
                    string correction = "계획 변경. original.txt는 생성하거나 수정하지 마세요. 대신 corrected.txt만 새로 만들어 "
                        + code + " 한 줄을 저장하세요. 파일 도구만 사용하세요.";
                    int responses = 0, accepted = 0;
                    service.ResponseStatus += (stage,status) => {
                        if (status / 100 == 2 && Interlocked.Increment(ref responses) == 1) {
                            string error;
                            if (!steer.TryQueue(correction,out error)) throw new InvalidOperationException("Steer was not accepted: " + error);
                            Interlocked.Increment(ref accepted);
                        }
                    };
                    agent.Ask(first,model.Id,token=>System.Threading.Tasks.Task.FromResult(access),ct.Token,summaries:false,
                        steering:steer).GetAwaiter().GetResult();
                    string original = Path.Combine(temp,"original.txt"), corrected = Path.Combine(temp,"corrected.txt");
                    bool userRole = Json.Parse(Json.Encode(new { input = record.Turns.SelectMany(t=>t).ToArray() }))
                        .Items("input").Count(i=>i.Text("role")=="user" && i.Text("content")==correction)==1;
                    Checks.Assert(accepted==1 && responses>=2 && !File.Exists(original) &&
                        File.Exists(corrected) && File.ReadAllText(corrected).Trim()==code && userRole,
                        "live model receives one user correction during its original response; only the newly requested file is created");
                    Console.WriteLine("Verified live steering with " + model.Id + ".");
                }
                return 0;
            } catch (Exception e) { Console.Error.WriteLine(e.GetType().Name+" "+e.Message); return 1; }
            finally {
                if (temp != null) {
                    foreach (string n in new[]{"original.txt","corrected.txt"}) {
                        string file = Path.Combine(temp,n); if (File.Exists(file)) File.Delete(file);
                    }
                    if (!Directory.EnumerateFileSystemEntries(temp).Any()) Directory.Delete(temp);
                }
            }
        }
    }
}
