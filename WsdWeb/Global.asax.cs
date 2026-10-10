using System;
using System.IO;
using System.Web;
using System.Web.Mvc;
using System.Web.Routing;
using WsdWeb.Utilities;

namespace WsdWeb
{
    public class MvcApplication : System.Web.HttpApplication
    {
        protected void Application_Start()
        {
            // 全局异常过滤器：MVC 动作里抛出的异常统一渲染 Views/Shared/Error.cshtml，
            // 不再把堆栈直接吐给浏览器。
            // 注意它内部会检查 HttpContext.IsCustomErrorEnabled，
            // 因此 Debug 配置（customErrors="Off"）下仍然显示详细错误，便于本地排障。
            GlobalFilters.Filters.Add(new HandleErrorAttribute());

            // 注册路由（含属性路由，供以后新增 JSON 接口时使用）
            RouteConfig.RegisterRoutes(RouteTable.Routes);

            // 启动时补齐老库缺失的列（Phone / Email / LastLoginTime / Remark）。
            // 失败不能阻断应用启动 —— 数据库暂时不可达时仍应让站点起来，
            // 错误留在日志里由运维排查。
            try
            {
                new WsdWeb.DAL.WsdDAL().EnsureSchema();
                FileLogger.Info("数据库结构检查完成");
            }
            catch (Exception ex)
            {
                FileLogger.Error("数据库结构检查失败（应用继续启动）", ex);
            }

            // 启动时顺带检查一次历史数据是否超期、需要自动清理。
            // 这样长时间停机后重启（停机期间没人上报、惰性检查不会触发）也能及时把超期数据清掉。
            // 与上面同理：失败不能阻断应用启动。
            try
            {
                AutoPurge.RunOnStartup();
            }
            catch (Exception ex)
            {
                FileLogger.Error("自动清理启动检查失败（应用继续启动）", ex);
            }
        }

        /// <summary>
        /// 兜底异常处理：走得到这里的是 MVC 管线之外的错误
        /// （模块异常、路由阶段异常等）。统一记日志并转到友好错误页。
        /// </summary>
        protected void Application_Error(object sender, EventArgs e)
        {
            var ex = Server.GetLastError();
            if (ex == null) return;

            var httpEx = ex as HttpException;
            var statusCode = httpEx != null ? httpEx.GetHttpCode() : 500;
            var isNotFound = statusCode == 404;

            // 404 多半是扫描器噪音，不写日志，免得把日志刷满
            if (!isNotFound)
                FileLogger.Error("未处理异常, 状态码=" + statusCode + ", 路径=" + Request.RawUrl, ex);

            Server.ClearError();
            Context.Response.TrySkipIisCustomErrors = true;
            Context.Response.StatusCode = isNotFound ? 404 : 500;

            var path = isNotFound ? "~/Error/NotFound" : "~/Error/ServerError";

            try
            {
                // TransferRequest 会重新走一遍完整管线，路由才能生效（IIS 集成模式）
                Context.Server.TransferRequest(path, false);
            }
            catch
            {
                try
                {
                    Context.Server.Transfer(path);
                }
                catch
                {
                    // 最后兜底：至少让客户端拿到正确的状态码
                    Context.Response.Write(isNotFound ? "404 Not Found" : "500 Internal Server Error");
                    Context.ApplicationInstance.CompleteRequest();
                }
            }
        }
    }
    public static class RouteConfig
    {
        public static void RegisterRoutes(RouteCollection routes)
        {
            routes.IgnoreRoute("{resource}.axd/{*pathInfo}");

            // 静态资源直通，不经过路由
            routes.IgnoreRoute("Content/{*pathInfo}");
            routes.IgnoreRoute("Scripts/{*pathInfo}");
            routes.IgnoreRoute("favicon.ico");
            routes.IgnoreRoute("robots.txt");

            // 注意：不要 IgnoreRoute("BoxData")。
            // 传感器上报是 POST /BoxData，靠下面的 Default 约定路由
            // 匹配到 BoxDataController.Index，忽略掉会直接让上报 404。

            // 属性路由：Api 系列控制器（[RoutePrefix("api")]）靠它注册。
            // 这是可选的前后端分离接口层，MVC 页面本身不依赖它。
            routes.MapMvcAttributeRoutes();

            // 页面路由：/Home/Index、/History/Index、/Device/Index 等
            routes.MapRoute(
                name: "Default",
                url: "{controller}/{action}/{id}",
                defaults: new { controller = "Home", action = "Index", id = UrlParameter.Optional }
            );
        }
    }
}
