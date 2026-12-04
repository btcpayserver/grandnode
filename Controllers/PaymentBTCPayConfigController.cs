using BTCPayServer.Client;
using Grand.Web.Common.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Payments.BTCPayServer.Models;

namespace Payments.BTCPayServer.Controllers
{
    public class PaymentBTCPayConfigController : BaseController
    {

        public PaymentBTCPayConfigController()
        {
        }


        [AllowAnonymous]
        [HttpPost]
        [IgnoreAntiforgeryToken]
        public IActionResult GetAutomaticApiKeyConfig(string state)
        {
            Request.Form.TryGetValue("apiKey", out var apiKey);
            Request.Form.TryGetValue("permissions[]", out var permissions);

            string? scope = null;
            var permissionValue = permissions.FirstOrDefault();
            if (permissionValue != null && Permission.TryParse(permissionValue, out var permission))
                scope = permission.Scope;

            var model = new BtcPayConfigModel(state, scope, apiKey.ToString());
            return View(model);
        }
    }
}
