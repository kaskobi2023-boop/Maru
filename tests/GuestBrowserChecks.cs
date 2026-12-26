using System;
using System.Linq;
using System.Security.AccessControl;
using Microsoft.Win32;

namespace Maru
{
    internal static class GuestBrowserChecks
    {
        private static bool Rejected(string url)
        {
            try { GuestBrowser.Arguments(url); return false; }
            catch (InvalidOperationException e) { return !e.Message.Contains("auth.openai.com") && !e.Message.Contains("state="); }
        }

        private static bool Protected(string sddl)
        {
            var acl = new DirectorySecurity();
            acl.SetSecurityDescriptorSddlForm(sddl);
            return GuestBrowser.ProtectedAccess(acl);
        }

        internal static void Run()
        {
            string callback = Uri.EscapeDataString("http://127.0.0.1:51782/auth/callback");
            string url = Service.Issuer + "/api/accounts/authorize?client_id=dynamic_agent_client" +
                "&ext_agent_host_id=" + Uri.EscapeDataString("urn:uuid:" + Guid.NewGuid()) + "&response_type=code" +
                "&redirect_uri=" + callback + "&resource=" + Uri.EscapeDataString(Service.Resource) +
                "&scope=" + Uri.EscapeDataString("openid profile email offline_access resource.invoke chatgpt.tokens.use.direct") +
                "&state=" + new string('a', 43) + "&nonce=" + new string('b', 43) + "&code_challenge_method=S256" +
                "&code_challenge=" + new string('c', 43) + "&agent_name_hint=Maru%20Local";
            string existing = url.Replace("dynamic_agent_client", "oaiapp_saved").Replace("agent_name_hint=Maru%20Local", "prompt=consent");
            Checks.Assert(new[] { url, existing }.All(value => GuestBrowser.Arguments(value) == "--guest --new-window \"" + value + "\""),
                "Chrome guest login uses one quoted OAuth argument for new and saved registrations");
            Checks.Assert(new[] {
                null, "", "chrome.exe", "file:///local", url.Replace("https://", "http://"),
                url.Replace("auth.openai.com", "auth.openai.com.invalid"), url.Replace("accounts/authorize", "accounts/other"),
                url.Replace(callback, Uri.EscapeDataString("https://example.invalid/auth/callback")),
                url.Replace("S256", "plain"), url + "&state=repeat", url + "#extra", url + "&unsupported=value",
                url + "\" --other", url + "\r\n", url + "\\", url + "\0", url + "%22", url + "%0A"
            }.All(Rejected), "guest launcher rejects foreign endpoints, invalid callbacks, duplicates and unsafe arguments without exposing the URL");

            int reads = 0;
            Checks.Assert(GuestBrowser.GuestAllowed(false, (hive, view) => { reads++; return view == RegistryView.Registry32 ? 1 : 0; }) &&
                reads == 2 && GuestBrowser.GuestAllowed(true, (hive, view) => null) &&
                !GuestBrowser.GuestAllowed(true, (hive, view) => "0"), "guest policy accepts absent or enabled DWORDs and checks only native views");
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
                    Checks.Assert(!GuestBrowser.GuestAllowed(true, (h, v) => h == hive && v == view ? 0 : 1),
                        "disabled Chrome guest policy is respected for " + hive + " " + view);
            Checks.Assert(Protected("O:BAG:SYD:(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRFX;;;BU)(A;OICIIO;GA;;;CO)") &&
                !Protected("O:BAG:SYD:(A;;FA;;;BA)(A;;FW;;;BU)") &&
                !Protected("O:SYG:SYD:(A;;FA;;;SY)(A;;GA;;;WD)") &&
                !Protected("O:BUG:SYD:(A;;FA;;;BA)"), "elevated Chrome launch rejects user-writable or user-owned installation paths");
        }
    }
}
