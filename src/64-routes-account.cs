// NkHub ; HTTP routes part (64-routes-account.cs) - split out of BuildRoutes() 2026-11-29, call order unchanged.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Runtime.InteropServices;
#if !NET8_0_OR_GREATER
using System.Web.Script.Serialization;
#endif
using System.Windows.Forms;
using System.Security.Cryptography;
namespace NkHub
{
    public partial class Server
    {
        static void BuildRoutesAccount()
        {
            // ---- 账号 ----
            Map("POST", "/api/accounts/save", ctx =>
                new { ok = true, message = Store.UpsertAccount(ReadJson(ctx)) });
            Map("POST", "/api/accounts/delete", ctx =>
            {
                var d = ReadJson(ctx);
                return new
                {
                    ok = true,
                    message = Store.DeleteAccount(
                        d.ContainsKey("name") ? Convert.ToString(d["name"]) : "",
                        d.ContainsKey("group") ? Convert.ToString(d["group"]) : "")
                };
            });
            Map("*", "/api/accounts/groups", ctx => Store.Groups());
            Map("POST", "/api/accounts/group/rename", ctx =>
            {
                var d = ReadJson(ctx);
                return new
                {
                    ok = true,
                    message = Store.RenameGroup(
                        d.ContainsKey("from") ? Convert.ToString(d["from"]) : "",
                        d.ContainsKey("to") ? Convert.ToString(d["to"]) : "")
                };
            });
            Map("POST", "/api/accounts/group/delete", ctx =>
            {
                var d = ReadJson(ctx);
                bool withAcc = d.ContainsKey("withAccounts") && Convert.ToBoolean(d["withAccounts"]);
                return new
                {
                    ok = true,
                    message = Store.DeleteGroup(
                        d.ContainsKey("group") ? Convert.ToString(d["group"]) : "", withAcc)
                };
            });
            Map("*", "/api/accounts/export.xlsx", ctx =>
            {
                var bytes = XlsxWriter.Accounts(Store.Accounts);
                string fn = "奶块账号数据_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".xlsx";
                ctx.Response.Headers["Content-Disposition"] =
                    "attachment; filename=\"" + fn + "\"; filename*=UTF-8''" + Uri.EscapeDataString(fn);
                ctx.Response.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.OutputStream.Close();
                return RouteHandled;
            });
            Map("POST", "/api/accounts/import.preview", ctx =>
            {
                var d = ReadJson(ctx);
                string b64 = d.ContainsKey("data") ? Convert.ToString(d["data"]) : "";
                if (b64.Length < 100) return new { ok = false, message = "没有收到文件内容" };
                try
                {
                    int comma = b64.IndexOf(",");
                    if (comma > 0) b64 = b64.Substring(comma + 1);
                    byte[] xraw = Convert.FromBase64String(b64);
                    var rows = XlsxReader.Read(xraw, 3000);
                    string diag;
                    var parsed = XlsxReader.ParseAccounts(rows, out diag);
                    return new
                    {
                        ok = true,
                        message = diag,
                        rows = rows.Count,
                        count = parsed.Count,
                        groups = parsed.GroupBy(a => a.group).Select(g => new
                        {
                            name = g.Key,
                            count = g.Count()
                        }).OrderByDescending(x => x.count).ToList(),
                        samples = parsed.Take(8).Select(a => new
                        {
                            group = a.group,
                            name = a.name,
                            account = a.account
                        }).ToList(),
                        accounts = parsed
                    };
                }
                catch (Exception ex) { return new { ok = false, message = "解析失败：" + ex.Message }; }
            });
            Map("POST", "/api/accounts/import.commit", ctx =>
            {
                var d = ReadJson(ctx);
                string mode = d.ContainsKey("mode") ? Convert.ToString(d["mode"]) : "append";
                var incoming = new List<Account>();
                object arr;
                if (d.TryGetValue("accounts", out arr))
                    incoming = Store.Ser.ConvertToType<List<Account>>(arr) ?? new List<Account>();
                if (incoming.Count == 0) return new { ok = false, message = "没有可导入的账号" };
                return Store.ImportAccounts(incoming, mode);
            });
            Map("*", "/api/accounts", ctx =>
            {
                string g = Q(ctx, "group", "all");
                string kw = Q(ctx, "q");
                var q = Store.Accounts.AsEnumerable();
                if (g != "all") q = q.Where(a => a.group == g);
                if (kw.Length > 0)
                    q = q.Where(a => S(a.name).Contains(kw) || S(a.account).Contains(kw)
                                  || S(a.roleName).Contains(kw) || S(a.job).Contains(kw));
                // v0.10.02：不再把明文密码放进列表返回（任何能访问本机端口的人都能读到）
                // 需要真密码时用 /api/accounts/secret 按单条取，或直接走 /api/login/prep
                return q.Select(a => new
                {
                    group = a.group, name = a.name, account = a.account,
                    password = string.IsNullOrEmpty(a.password) ? "" : (a.password.Length <= 2 ? "••" : "••••••"),
                    hasPwd = !string.IsNullOrEmpty(a.password),
                    secondPwd = string.IsNullOrEmpty(a.secondPwd) ? "" : "••••",
                    hasSecondPwd = !string.IsNullOrEmpty(a.secondPwd),
                    roleName = a.roleName, job = a.job, level = a.level, mount = a.mount,
                    progress = a.progress, farmSpot = a.farmSpot, focus = a.focus,
                    daily = a.daily, t5 = a.t5, t6 = a.t6, t7 = a.t7, t8 = a.t8, note = a.note
                }).ToList();
            });
            Map("*", "/api/accounts/secret", ctx =>
            {
                // v0.10.02：按登录账号单条取密码（供「复制密码」用，不批量暴露）
                // v0.13：磁盘与内存中均为密文（dpapi:），这里就地解密后返回明文
                string acc = Q(ctx, "account");
                var sec = Store.Accounts.FirstOrDefault(a => a.account == acc)
                       ?? Store.Accounts.FirstOrDefault(a => a.name == acc);
                return sec == null
                    ? (object)new { ok = false, message = "找不到这个账号" }
                    : (object)new { ok = true, account = sec.account, password = Store.Dec(sec.password), secondPwd = Store.Dec(sec.secondPwd) };
            });
        }
    }
}
