using System;
using System.Web;
using System.Web.Mvc;
using System.Web.Security;
using WsdWeb.DAL;
using WsdWeb.Utilities;

namespace WsdWeb.Controllers
{
    /// <summary>
    /// 账号: 登录 / 登出。
    ///
    /// 匿名只放开 Login / Logout 两个动作（显式打 [AllowAnonymous]），
    /// 不再对整个控制器放开，避免以后新增动作时漏掉权限校验。
    /// </summary>
    public class AccountController : Controller
    {
        private static readonly WsdDAL Dal = new WsdDAL();

        // GET: /Account/Login
        [AllowAnonymous]
        public ActionResult Login(string returnUrl)
        {
            if (User.Identity.IsAuthenticated)
                return RedirectToAction("Index", "Home");

            ViewBag.ReturnUrl = returnUrl;
            return View();
        }

        // POST: /Account/Login
        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public ActionResult Login(string userName, string password, string returnUrl)
        {
            ViewBag.ReturnUrl = returnUrl;

            if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(password))
            {
                ViewBag.Error = "请输入用户名和密码";
                return View();
            }

            var loginName = userName.Trim();

            // 密码爆破防护
            int waitSeconds;
            if (LoginThrottle.IsLocked(loginName, out waitSeconds))
            {
                ViewBag.Error = string.Format("密码错误次数过多，请约 {0} 分钟后重试",
                    Math.Max(1, (int)Math.Ceiling(waitSeconds / 60.0)));
                FileLogger.Warn("登录被限流: " + loginName);
                return View();
            }

            UserModel user;
            try
            {
                user = Dal.GetUserByUserName(loginName);
            }
            catch (Exception ex)
            {
                // 数据库不可用时给友好提示，同时留下日志便于排查
                FileLogger.Error("登录查询用户失败: " + loginName, ex);
                ViewBag.Error = "系统繁忙，请稍后重试";
                return View();
            }

            if (user == null || !user.IsEnabled || !CryptoHelper.Verify(password, user.PasswordHash))
            {
                LoginThrottle.RecordFailure(loginName);
                FileLogger.Warn(string.Format("登录失败: {0} ({1})", loginName,
                    user == null ? "用户不存在" : (!user.IsEnabled ? "账号已停用" : "密码错误")));
                ViewBag.Error = "用户名或密码错误";
                return View();
            }

            LoginThrottle.Reset(loginName);

            // 写入 Forms 认证票据，UserData = 真实姓名|角色名|角色Id
            var ticket = new FormsAuthenticationTicket(
                1,
                user.UserName,
                DateTime.Now,
                DateTime.Now.AddMinutes(120),
                false,
                user.RealName + "|" + user.RoleName + "|" + user.RoleId);

            var cookie = new HttpCookie(
                FormsAuthentication.FormsCookieName,
                FormsAuthentication.Encrypt(ticket));
            Response.Cookies.Add(cookie);

            FileLogger.Info("登录成功: " + loginName);

            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
                return Redirect(returnUrl);

            return RedirectToAction("Index", "Home");
        }

        // GET: /Account/Logout
        [HttpGet]
        [AllowAnonymous]
        public ActionResult Logout()
        {
            FormsAuthentication.SignOut();
            return RedirectToAction("Login");
        }
    }
}
