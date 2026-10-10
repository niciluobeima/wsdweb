using System.Web.Mvc;

namespace WsdWeb.Controllers
{
    /// <summary>
    /// 统一错误页。
    ///
    /// 必须 AllowAnonymous：未登录用户遇到 404/500 时如果被重定向到登录页，
    /// 会形成"想看错误页 → 被要求登录 → 登录后又跳回来"的循环。
    /// 同时这些页面不继承 BaseController，因此不查数据库 ——
    /// 数据库故障时错误页本身也必须能正常显示。
    /// </summary>
    [AllowAnonymous]
    public class ErrorController : Controller
    {
        // GET: /Error/NotFound
        public ActionResult NotFound()
        {
            Response.TrySkipIisCustomErrors = true;
            Response.StatusCode = 404;
            return View();
        }

        // GET: /Error/Forbidden
        public ActionResult Forbidden()
        {
            Response.TrySkipIisCustomErrors = true;
            Response.StatusCode = 403;
            return View();
        }

        // GET: /Error/ServerError
        public ActionResult ServerError()
        {
            Response.TrySkipIisCustomErrors = true;
            Response.StatusCode = 500;
            return View();
        }
    }
}
