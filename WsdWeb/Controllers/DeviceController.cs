using System;
using System.Web.Mvc;
using WsdWeb.DAL;
using WsdWeb.Utilities;

namespace WsdWeb.Controllers
{
    /// <summary>
    /// 设备管理: 列表 / 新建 / 编辑 / 删除 (含温湿度报警阈值)
    /// </summary>
    [Authorize]
    public class DeviceController : BaseController
    {
        // GET: /Device
        public ActionResult Index(string keyword)
        {
            ViewBag.Keyword = keyword;
            var list = Dal.GetDevices(keyword);
            return View(list);
        }

        // GET: /Device/Create
        public ActionResult Create()
        {
            return View(new DeviceModel { IsEnabled = true });
        }

        // POST: /Device/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult Create(DeviceModel m)
        {
            ValidateDevice(m, true);

            if (!ModelState.IsValid)
                return View(m);

            try
            {
                Dal.SaveDevice(m);
            }
            catch (Exception ex)
            {
                FileLogger.Error("新建设备失败, 编号=" + m.DeviceNumber, ex);
                ModelState.AddModelError("", "保存失败，请稍后重试");
                return View(m);
            }

            FileLogger.Info(string.Format("新建设备 {0} by {1}", m.DeviceNumber, CurrentLoginName));
            return RedirectToAction("Index");
        }

        // GET: /Device/Edit/1
        [HttpGet]
        public ActionResult Edit(int? id)
        {
            // id 实际传的是 DeviceNumber（设备对外的业务主键）
            if (!id.HasValue)
                return RedirectToAction("Index");

            var m = Dal.GetDevice(id.Value);
            if (m == null) return HttpNotFound();

            return View(m);
        }

        // POST: /Device/Edit/1
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult Edit(DeviceModel m)
        {
            ValidateDevice(m, false);

            if (!ModelState.IsValid)
                return View(m);

            try
            {
                Dal.SaveDevice(m);
            }
            catch (Exception ex)
            {
                FileLogger.Error("更新设备失败, 编号=" + m.DeviceNumber, ex);
                ModelState.AddModelError("", "保存失败，请稍后重试");
                return View(m);
            }

            FileLogger.Info(string.Format("更新设备 {0} by {1}", m.DeviceNumber, CurrentLoginName));
            return RedirectToAction("Index");
        }

        // POST: /Device/Delete/1
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult Delete(int id)
        {
            try
            {
                var historyCount = Dal.GetDeviceHistoryCount(id);

                // 级联清除实时值与历史数据，避免设备编号被复用时混入旧数据
                Dal.DeleteDevice(id);

                FileLogger.Info(string.Format("删除设备 {0}，同时清除历史 {1} 行，by {2}",
                    id, historyCount, CurrentLoginName));
            }
            catch (Exception ex)
            {
                FileLogger.Error("删除设备失败, 编号=" + id, ex);
                TempData["DeviceMessage"] = "删除失败：" + ex.Message;
            }

            return RedirectToAction("Index");
        }

        /// <summary>
        /// 设备表单校验。设备名称对应 Device 表的 NOT NULL 列，不能为空。
        /// 说明：温湿度上下限由硬件设置，软件不再配置，因此不再校验阈值。
        /// </summary>
        private void ValidateDevice(DeviceModel m, bool isCreate)
        {
            if (m.DeviceNumber <= 0)
                ModelState.AddModelError("DeviceNumber", "设备编号必须大于 0");
            else if (isCreate && Dal.DeviceExists(m.DeviceNumber))
                ModelState.AddModelError("DeviceNumber", "该设备编号已存在，请直接编辑，或改用其他编号");

            if (string.IsNullOrWhiteSpace(m.DeviceName))
                ModelState.AddModelError("DeviceName", "请填写设备名称");
        }
    }
}
