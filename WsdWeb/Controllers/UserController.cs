using System;
using System.Linq;
using System.Web.Mvc;
using WsdWeb.DAL;
using WsdWeb.Utilities;

namespace WsdWeb.Controllers
{
    /// <summary>
    /// 用户管理（仅管理员）: 列表 / 新建 / 编辑 / 重置密码 / 启用停用 / 删除。
    ///
    /// 安全约束：任何操作都不得把系统里最后一个启用状态的管理员
    /// 降级、停用或删除，否则将再也无人能进入本模块。
    /// </summary>
    [Authorize]
    public class UserController : BaseController
    {
        protected override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            base.OnActionExecuting(filterContext);

            if (!IsAdmin)
            {
                FileLogger.Warn("非管理员尝试访问用户管理: " + CurrentLoginName);
                filterContext.Result = new HttpStatusCodeResult(403, "只有管理员可以管理用户");
            }
        }

        // GET: /User
        public ActionResult Index()
        {
            return View(Dal.GetUsers());
        }

        // GET: /User/Create
        // 显式标 [HttpGet]：与本控制器的 [HttpPost] Create 区分开，
        // 否则 MVC 会因同名动作无法判定而抛"动作不明确"的歧义匹配异常
        [HttpGet]
        public ActionResult Create()
        {
            ViewBag.Roles = Dal.GetRoles();
            return View();
        }

        // POST: /User/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult Create(string userName, string password, string confirmPassword,
            string realName, int roleId, bool isEnabled)
        {
            ViewBag.Roles = Dal.GetRoles();
            ViewBag.UserName2 = userName;
            ViewBag.RealName2 = realName;
            ViewBag.RoleId2 = roleId;
            ViewBag.IsEnabled2 = isEnabled;

            var error = ValidateNewUser(userName, password, confirmPassword, roleId);
            if (error != null)
            {
                ViewBag.Error = error;
                return View();
            }

            try
            {
                Dal.InsertUser(userName.Trim(), CryptoHelper.HashPassword(password),
                    string.IsNullOrWhiteSpace(realName) ? userName.Trim() : realName.Trim(),
                    roleId, isEnabled);
            }
            catch (Exception ex)
            {
                FileLogger.Error("新建用户失败: " + userName, ex);
                ViewBag.Error = "保存失败，请检查用户名是否重复";
                return View();
            }

            FileLogger.Info(string.Format("新建用户 {0}（角色 {1}）by {2}", userName.Trim(), roleId, CurrentLoginName));
            return RedirectToAction("Index");
        }

        // GET: /User/Edit/2
        [HttpGet]
        public ActionResult Edit(int? id)
        {
            if (!id.HasValue) return RedirectToAction("Index");

            var user = Dal.GetUserById(id.Value);
            if (user == null) return HttpNotFound();

            ViewBag.Roles = Dal.GetRoles();
            return View(user);
        }

        // POST: /User/Edit/2
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult Edit(int id, string realName, int roleId, bool isEnabled)
        {
            var user = Dal.GetUserById(id);
            if (user == null) return HttpNotFound();

            ViewBag.Roles = Dal.GetRoles();

            if (!Dal.GetRoles().Any(r => r.Id == roleId))
            {
                ViewBag.Error = "请选择有效的角色";
                return View(user);
            }

            // 防止把最后一个管理员降级或停用
            var losingAdmin = (user.RoleId == AdminRoleId && user.IsEnabled)
                              && (roleId != AdminRoleId || !isEnabled);
            if (losingAdmin && Dal.CountOtherEnabledAdmins(id) == 0)
            {
                ViewBag.Error = "系统必须保留至少一个启用状态的管理员";
                return View(user);
            }

            try
            {
                Dal.UpdateUser(id, realName, roleId, isEnabled);
            }
            catch (Exception ex)
            {
                FileLogger.Error("更新用户失败: " + user.UserName, ex);
                ViewBag.Error = "保存失败，请稍后重试";
                return View(user);
            }

            FileLogger.Info(string.Format("更新用户 {0}（角色 {1}，启用 {2}）by {3}",
                user.UserName, roleId, isEnabled, CurrentLoginName));
            return RedirectToAction("Index");
        }

        // POST: /User/ResetPassword/2
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult ResetPassword(int id, string newPassword, string confirmPassword)
        {
            var user = Dal.GetUserById(id);
            if (user == null) return HttpNotFound();

            if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < CryptoHelper.MinPasswordLength)
            {
                TempData["UserMessage"] = string.Format("重置失败：新密码长度不能少于 {0} 位", CryptoHelper.MinPasswordLength);
                return RedirectToAction("Edit", new { id });
            }

            if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
            {
                TempData["UserMessage"] = "重置失败：两次输入的密码不一致";
                return RedirectToAction("Edit", new { id });
            }

            try
            {
                Dal.UpdatePassword(id, CryptoHelper.HashPassword(newPassword));
            }
            catch (Exception ex)
            {
                FileLogger.Error("重置密码失败: " + user.UserName, ex);
                TempData["UserMessage"] = "重置失败，请稍后重试";
                return RedirectToAction("Edit", new { id });
            }

            FileLogger.Info(string.Format("重置用户 {0} 的密码 by {1}", user.UserName, CurrentLoginName));
            TempData["UserMessage"] = "密码已重置";
            return RedirectToAction("Edit", new { id });
        }

        // POST: /User/Delete/2
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult Delete(int id)
        {
            var user = Dal.GetUserById(id);
            if (user == null) return RedirectToAction("Index");

            if (string.Equals(user.UserName, CurrentLoginName, StringComparison.OrdinalIgnoreCase))
            {
                TempData["UserMessage"] = "不能删除当前登录的账号";
                return RedirectToAction("Index");
            }

            if (user.RoleId == AdminRoleId && user.IsEnabled && Dal.CountOtherEnabledAdmins(id) == 0)
            {
                TempData["UserMessage"] = "系统必须保留至少一个启用状态的管理员";
                return RedirectToAction("Index");
            }

            try
            {
                Dal.DeleteUser(id);
            }
            catch (Exception ex)
            {
                FileLogger.Error("删除用户失败: " + user.UserName, ex);
                TempData["UserMessage"] = "删除失败，请稍后重试";
                return RedirectToAction("Index");
            }

            FileLogger.Info(string.Format("删除用户 {0} by {1}", user.UserName, CurrentLoginName));
            TempData["UserMessage"] = "用户已删除";
            return RedirectToAction("Index");
        }

        private string ValidateNewUser(string userName, string password, string confirmPassword, int roleId)
        {
            if (string.IsNullOrWhiteSpace(userName)) return "请输入用户名";

            var name = userName.Trim();
            if (name.Length > 50) return "用户名不能超过 50 个字符";

            if (string.IsNullOrWhiteSpace(password)) return "请输入密码";
            if (password.Length < CryptoHelper.MinPasswordLength)
                return string.Format("密码长度不能少于 {0} 位", CryptoHelper.MinPasswordLength);
            if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
                return "两次输入的密码不一致";

            if (!Dal.GetRoles().Any(r => r.Id == roleId)) return "请选择有效的角色";

            if (Dal.UserNameExists(name, 0)) return "用户名已存在";

            return null;
        }
    }
}
