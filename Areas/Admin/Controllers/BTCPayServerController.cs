using BTCPayServer.Client;
using Grand.Business.Core.Interfaces.Common.Configuration;
using Grand.Business.Core.Interfaces.Common.Localization;
using Grand.Business.Core.Interfaces.Common.Security;
using Grand.Business.Core.Interfaces.Common.Stores;
using Grand.Domain.Common;
using Grand.Domain.Customers;
using Grand.Domain.Payments;
using Grand.Domain.Permissions;
using Grand.Infrastructure;
using Grand.Web.Common.Controllers;
using Grand.Web.Common.Filters;
using Grand.Web.Common.Security.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Payments.BTCPayServer.Models;
using Payments.BTCPayServer.Services;
using System.Web;

namespace Payments.BTCPayServer.Controllers
{
    [Area("Admin")]
    [AuthorizeAdmin]
    [PermissionAuthorize(PermissionSystemName.PaymentMethods)]
    public class BTCPayServerController : BasePaymentController
    {
        #region Fields

        private readonly IContextAccessor _contextAccessor;
        private readonly IStoreService _storeService;
        private readonly ISettingService _settingService;
        private readonly ITranslationService _translationService;
        private readonly IPermissionService _permissionService;
        private readonly LinkGenerator _linkGenerator;
        private readonly PaymentSettings _paymentSettings;
        private readonly Func<BtcPayService> _btcPayService;
        private readonly ILogger<BTCPayServerController> _logger;

        #endregion

        #region Ctor

        public BTCPayServerController(
            IContextAccessor contextAccessor,
            LinkGenerator linkGenerator,
            IStoreService storeService,
            ISettingService settingService,
            ITranslationService translationService,
            PaymentSettings settings,
            ILogger<BTCPayServerController> logger,
            IPermissionService permissionService,
            Func<BtcPayService> btcPayService)
        {
            _linkGenerator = linkGenerator;
            _contextAccessor = contextAccessor;
            _storeService = storeService;
            _settingService = settingService;
            _translationService = translationService;
            _permissionService = permissionService;
            _paymentSettings = settings;
            _logger = logger;
            _btcPayService = btcPayService;

        }

        #endregion

        #region Methods

        private async Task<string> GetActiveStore()
        {
            var stores = await _storeService.GetAllStores();
            if (stores.Count == 1)
                return stores.FirstOrDefault()!.Id;

            var storeId = _contextAccessor.WorkContext.CurrentCustomer.GetUserFieldFromEntity<string>(SystemCustomerFieldNames.AdminAreaStoreScopeConfiguration);
            var store = await _storeService.GetStoreById(storeId);

            return store != null ? store.Id : "";
        }

        public async Task<IActionResult> Configure()
        {
            if (!await _permissionService.Authorize(StandardPermission.ManagePaymentMethods))
                return AccessDeniedView();

            //load settings for a chosen store scope
            var storeScope = await GetActiveStore();
            var btcPaySettings = await _settingService.LoadSetting<BtcPaySettings>(storeScope);

            var model = new ConfigurationModel {
                BtcPayUrl = string.IsNullOrWhiteSpace(btcPaySettings.BtcPayUrl) ? "" : btcPaySettings.BtcPayUrl,
                ApiKey = string.IsNullOrWhiteSpace(btcPaySettings.ApiKey) ? "" : btcPaySettings.ApiKey,
                BtcPayStoreID = string.IsNullOrWhiteSpace(btcPaySettings.BtcPayStoreID) ? "" : btcPaySettings.BtcPayStoreID,
                WebHookSecret = string.IsNullOrWhiteSpace(btcPaySettings.WebHookSecret) ? "" : btcPaySettings.WebHookSecret,
                AdditionalFee = btcPaySettings.AdditionalFee,
                AdditionalFeePercentage = btcPaySettings.AdditionalFeePercentage,
                StoreScope = storeScope
            };
            var store = await _storeService.GetStoreById(storeScope);

            ViewBag.UrlWebHook = (store.SslEnabled ? store.SecureUrl : store.Url) + "PaymentBTCPayServer/Process";

            return View(model);
        }

        [HttpPost]
        public async Task<IActionResult> Configure(ConfigurationModel model, string? command = null)
        {
            if (!await _permissionService.Authorize(StandardPermission.ManagePaymentMethods))
                return AccessDeniedView();

            //load settings for a chosen store scope
            var storeScope = await GetActiveStore();
            var settings = await _settingService.LoadSetting<BtcPaySettings>(storeScope);

            // the credential fields are masked; a blank submit means
            // "keep the stored value"
            if (string.IsNullOrWhiteSpace(model.ApiKey))
                model.ApiKey = settings.ApiKey;
            if (string.IsNullOrWhiteSpace(model.WebHookSecret))
                model.WebHookSecret = settings.WebHookSecret;

            if (command == "delete")
            {
                settings.ApiKey = "";
                settings.BtcPayStoreID = "";
                settings.WebHookSecret = "";
                settings.BtcPayUrl = "";
                settings.Authorizestate = "";
                await _settingService.SaveSetting<BtcPaySettings>(settings, storeScope);
                await _settingService.ClearCache();
                ModelState.Clear();

                _paymentSettings.ActivePaymentProviderSystemNames.Remove("Payments.BTCPayServer");

                Success("Settings cleared and payment method deactivated");
                return await Configure();
            }

            if (command == "activate" && model.IsConfigured())
            {
                _paymentSettings.ActivePaymentProviderSystemNames.Add("Payments.BTCPayServer");

                await _settingService.SaveSetting<PaymentSettings>(_paymentSettings, storeScope);
                await _settingService.ClearCache();

                Success("Payment method activated");
            }

            if (command == "getautomaticapikeyconfig")
            {
                Uri? btcpayUri = null;
                if (string.IsNullOrEmpty(model.BtcPayUrl) ||
                    !Uri.TryCreate(model.BtcPayUrl, UriKind.Absolute, out btcpayUri) ||
                    btcpayUri == null)
                {
                    Error("Cannot generate automatic configuration URL. Please check your BTCPay URL.");
                    return await Configure();
                }

                // pending configuration: the state token, its expiry and the
                // BTCPay url travel together and are only applied to the
                // active settings after the flow completes; the previous
                // configuration stays intact when the flow is abandoned
                var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                var expiry = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeSeconds().ToString();
                var pendingUrl = EncodeUrlSafeBase64(Encoding.UTF8.GetBytes(btcpayUri.ToString()));
                settings.Authorizestate = $"{token}:{expiry}:{pendingUrl}";
                await _settingService.SaveSetting<BtcPaySettings>(settings, storeScope);
                await _settingService.ClearCache();

                string? result = GetRedirectUri(btcpayUri, settings.Authorizestate);
                if (result != null)
                {
                    return Redirect(result);
                }

                Error("Cannot generate automatic configuration URL. Please check your BTCPay URL.");
                return await Configure();
            }


            //save settings
            settings.BtcPayUrl = model.BtcPayUrl?.Trim();
            settings.ApiKey = model.ApiKey?.Trim();
            settings.BtcPayStoreID = model.BtcPayStoreID?.Trim();
            settings.WebHookSecret = model.WebHookSecret?.Trim();
            settings.AdditionalFee = model.AdditionalFee;
            settings.AdditionalFeePercentage = model.AdditionalFeePercentage;

            /* We do not clear cache after each setting update.
             * This behavior can increase performance because cached settings will not be cleared 
             * and loaded from database after each update */

            await _settingService.SaveSetting(settings, storeScope);

            //now clear settings cache
            await _settingService.ClearCache();

            Success(_translationService.GetResource("Admin.Plugins.Saved"));

            return await Configure();
        }


        [HttpPost]
        [IgnoreAntiforgeryToken]
        public async Task<IActionResult> GetAutomaticApiKeyConfig(BtcPayConfigModel model)
        {
            // the pending authorization is bound to the store it was issued
            // for; the request's store context does not necessarily match
            var storeId = "";
            var pendingState = "";
            foreach (var store in await _storeService.GetAllStores())
            {
                var pending = await _settingService.LoadSetting<BtcPaySettings>(store.Id);
                if (!string.IsNullOrEmpty(pending.Authorizestate) &&
                    model.State == pending.Authorizestate)
                {
                    storeId = store.Id;
                    pendingState = pending.Authorizestate;
                    break;
                }
            }

            // the state was issued when the merchant clicked "Configure automatically";
            // format {token}:{expiry unix seconds}:{base64url btcpay url}
            var stateParts = pendingState.Split(':');
            if (stateParts.Length != 3 ||
                !long.TryParse(stateParts[1], out var expiry) ||
                expiry < DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                _logger.LogError("GetAutomaticApiKeyConfig(): invalid or expired state");
                return NotFound();
            }

            var settings = await _settingService.LoadSetting<BtcPaySettings>(storeId);

            // consume the state before any external call; one pending
            // authorization can only be completed once
            settings.Authorizestate = "";
            await _settingService.SaveSetting<BtcPaySettings>(settings, storeId);
            await _settingService.ClearCache();

            var pendingUrl = Encoding.UTF8.GetString(DecodeUrlSafeBase64(stateParts[2]));

            try
            {
                settings.BtcPayUrl = pendingUrl;
                settings.ApiKey = model.ApiKey;
                settings.BtcPayStoreID = model.Scope;

                if (string.IsNullOrEmpty(settings.BtcPayStoreID))
                {
                    settings.BtcPayStoreID = await _btcPayService().GetStoreId(settings);
                }

                // (re)create the webhook for this store url; switching to
                // another BTCPay instance or store rotates the secret instead
                // of keeping an incompatible one
                var store = await _storeService.GetStoreById(storeId);
                var webhookUrl = (store.SslEnabled ? store.SecureUrl : store.Url) + "PaymentBTCPayServer/Process";
                settings.WebHookSecret = await _btcPayService().CreateWebHook(settings, webhookUrl);
            }
            catch (Exception ex)
            {
                _logger.LogError("GetAutomaticApiKeyConfig(): " + ex.Message);
                Error("Automatic configuration failed. The previous configuration was kept.");
                return RedirectToAction(nameof(Configure));
            }

            // all required settings verified - activate the payment method
            // for the store the authorization was issued for
            var paymentSettings = await _settingService.LoadSetting<PaymentSettings>(storeId);
            paymentSettings.ActivePaymentProviderSystemNames.Add("Payments.BTCPayServer");
            await _settingService.SaveSetting<PaymentSettings>(paymentSettings, storeId);
            await _settingService.SaveSetting<BtcPaySettings>(settings, storeId);
            await _settingService.ClearCache();

            Success("Settings automatically configured and payment method activated.");
            return RedirectToAction(nameof(Configure));

        }

        private static string EncodeUrlSafeBase64(byte[] data)
        {
            return Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }

        private static byte[] DecodeUrlSafeBase64(string data)
        {
            var padded = data.Replace('-', '+').Replace('_', '/');
            var padding = (4 - padded.Length % 4) % 4;
            return Convert.FromBase64String(padded.PadRight(padded.Length + padding, '='));
        }

        private string? GetRedirectUri(Uri btcpayUri, string state)
        {
            if (btcpayUri == null || string.IsNullOrEmpty(state))
            {
                return null;
            }

            var myStore = _contextAccessor.StoreContext.CurrentStore;

            var adminUrl = new Uri(new Uri("https://" + Request.Host.Value),
                _linkGenerator.GetPathByAction(HttpContext, "GetAutomaticApiKeyConfig", "PaymentBTCPayConfig",
                    new { state = state, area = "" }));
            var uri = BTCPayServerClient.GenerateAuthorizeUri(btcpayUri,
                new[]
                {
                    Policies.CanCreateInvoice, // create invoices for payment
                    Policies.CanViewInvoices, // fetch created invoices to check status
                    Policies.CanModifyInvoices, // able to mark an invoice invalid in case merchant wants to void the order
                    Policies.CanModifyWebhooks, // able to create the webhook required automatically
                    Policies.CanViewStoreSettings, // able to fetch rates
                    Policies.CanCreateNonApprovedPullPayments // able to create refunds
                },
                true, true, ($"GrandNode{myStore.Id}", adminUrl));
            return uri + $"&applicationName={HttpUtility.UrlEncode(myStore.Name)}";
        }

        #endregion


    }
}