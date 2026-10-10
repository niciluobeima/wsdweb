using System;
using System.Web.Mvc;
using WsdWeb.DAL;
using WsdWeb.Utilities;

namespace WsdWeb.Controllers
{
    /// <summary>
    /// 个人账号: 修改密码。
    /// 独立于 AccountController，避免与匿名登录逻辑互相影响。
    /// </summary>
    [Authorize]
    public class ProfileController : BaseController
    {
        // GET: /Profile/ChangePassword
        // 显式标 [HttpGet]：与下面的 [HttpPost] ChangePassword 区分开，避免同名动作歧义匹配
        [HttpGet]
        public ActionResult ChangePassword()
        {
            return View();
        }

        // POST: /Profile/ChangePassword
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult ChangePassword(string oldPassword, string newPassword, string confirmPassword)
        {
            if (string.IsNullOrWhiteSpace(oldPassword) || string.IsNullOrWhiteSpace(newPassword))
            {
                ViewBag.Error = "请填写原密码和新密码";
                return View();
            }

            if (newPassword.Length < CryptoHelper.MinPasswordLength)
            {
                ViewBag.Error = string.Format("新密码长度不能少于 {0} 位", CryptoHelper.MinPasswordLength);
                return View();
            }

            if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
            {
                ViewBag.Error = "两次输入的新密码不一致";
                return View();
            }

            if (string.Equals(oldPassword, newPassword, StringComparison.Ordinal))
            {
                ViewBag.Error = "新密码不能与原密码相同";
                return View();
            }

            UserModel user;
            try
            {
                user = Dal.GetUserByUserName(CurrentLoginName);
            }
            catch (Exception ex)
            {
                FileLogger.Error("修改密码查询用户失败: " + CurrentLoginName, ex);
                ViewBag.Error = "系统繁忙，请稍后重试";
                return View();
            }

            if (user == null)
            {
                ViewBag.Error = "账号不存在，请重新登录";
                return View();
            }

            if (!CryptoHelper.Verify(oldPassword, user.PasswordHash))
            {
                FileLogger.Warn("修改密码失败，原密码错误: " + CurrentLoginName);
                ViewBag.Error = "原密码不正确";
                return View();
            }

            // HashPassword 输出 PBKDF2 格式，老账号改密后即自动完成哈希算法升级
            Dal.UpdatePassword(user.Id, CryptoHelper.HashPassword(newPassword));
            FileLogger.Info("修改密码成功: " + CurrentLoginName);

            ViewBag.Success = "密码修改成功，下次登录请使用新密码";
            return View();
        }
    }
}
