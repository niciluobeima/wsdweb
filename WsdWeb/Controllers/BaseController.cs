using System;
using System.Web.Mvc;
using System.Web.Security;
using WsdWeb.DAL;

namespace WsdWeb.Controllers
{
    /// <summary>
    /// 受保护控制器的基类：解析当前登录用户身份，
    /// 并把用户名 / 角色注入 ViewBag，供 _Layout 顶部导航与权限判断使用。
    /// </summary>
    [Authorize]
    public class BaseController : Controller
    {
        /// <summary>管理员角色 Id，与 Roles 表种子数据一致</summary>
        protected const int AdminRoleId = 1;

        protected WsdDAL Dal = new WsdDAL();

        /// <summary>当前用户登录名</summary>
        protected string CurrentLoginName { get; private set; }

        /// <summary>当前用户真实姓名（票据里有就用票据的）</summary>
        protected string CurrentRealName { get; private set; }

        /// <summary>当前用户角色名</summary>
        protected string CurrentRoleName { get; private set; }

        /// <summary>当前用户角色 Id</summary>
        protected int CurrentRoleId { get; private set; }

        /// <summary>是否为管理员</summary>
        protected bool IsAdmin { get { return CurrentRoleId == AdminRoleId; } }

        protected override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            base.OnActionExecuting(filterContext);

            CurrentLoginName = User.Identity.Name ?? string.Empty;
            CurrentRealName = CurrentLoginName;
            CurrentRoleName = string.Empty;
            CurrentRoleId = 0;

            var cookie = Request.Cookies[FormsAuthentication.FormsCookieName];
            if (cookie != null)
            {
                try
                {
                    var ticket = FormsAuthentication.Decrypt(cookie.Value);
                    if (ticket != null && !string.IsNullOrEmpty(ticket.UserData))
                    {
                        // 票据格式：真实姓名|角色名|角色Id
                        var parts = ticket.UserData.Split('|');
                        if (parts.Length > 0 && !string.IsNullOrEmpty(parts[0])) CurrentRealName = parts[0];
                        if (parts.Length > 1) CurrentRoleName = parts[1];
                        if (parts.Length > 2)
                        {
                            int roleId;
                            if (int.TryParse(parts[2], out roleId)) CurrentRoleId = roleId;
                        }
                    }
                }
                catch
                {
                    // 票据损坏时退化为仅使用登录名，不影响页面渲染
                }
            }

            // 兼容升级前签发、只有两段 UserData 的旧票据
            if (CurrentRoleId == 0 && CurrentRoleName == "管理员") CurrentRoleId = AdminRoleId;

            ViewBag.UserName = CurrentRealName;
            ViewBag.UserRole = CurrentRoleName;
            ViewBag.IsAdmin = IsAdmin;
        }
    }
}
