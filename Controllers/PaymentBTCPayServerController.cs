using BTCPayServer.Client.Models;
using Grand.Business.Core.Interfaces.Checkout.Orders;
using Grand.Business.Core.Interfaces.Common.Configuration;
using Grand.Web.Common.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Payments.BTCPayServer;
using Payments.BTCPayServer.Services;

namespace BTCPayServer.Controllers
{
    public class PaymentBTCPayServerController : BasePaymentController
    {
        private readonly ISettingService _settingService;
        private readonly IOrderService _orderService;
        private readonly ILogger<PaymentBTCPayServerController> _logger;
        private readonly Func<BtcPayService> _btcPayService;

        public PaymentBTCPayServerController(IOrderService orderService,
            ISettingService settingService,
            ILogger<PaymentBTCPayServerController> logger,
            Func<BtcPayService> btcPayService)
        {
            _settingService = settingService;
            _orderService = orderService;
            _logger = logger;
            _btcPayService = btcPayService;
        }


        [HttpPost]
        public async Task<IActionResult> Process([FromHeader(Name = "BTCPAY-SIG")] string BtcPaySig)
        {
            try
            {
                string jsonStr = await new StreamReader(Request.Body).ReadToEndAsync();
                var webhookEvent = JsonConvert.DeserializeObject<WebhookInvoiceEvent>(jsonStr);
                if (webhookEvent is null || webhookEvent?.InvoiceId?.StartsWith("__test__") is true || webhookEvent?.Type == WebhookEventType.InvoiceCreated)
                {
                    return Ok();
                }

                if (webhookEvent?.InvoiceId is null || webhookEvent.Metadata?.TryGetValue("orderId", out var orderIdToken) is not true || orderIdToken.ToString() is not { } orderId || !Guid.TryParse(orderId, out var orderGuid))
                {
                    _logger.LogError("Missing fields in request");
                    return StatusCode(StatusCodes.Status422UnprocessableEntity);
                }

                var order = await _orderService.GetOrderByGuid(orderGuid);
                if (order == null)
                {
                    _logger.LogError("Order not found");
                    return StatusCode(StatusCodes.Status422UnprocessableEntity);
                }


                var settings = await _settingService.LoadSetting<BtcPaySettings>(order.StoreId);

                // webhooks are only processed for stores with a configured
                // webhook secret; without it the signature cannot be verified
                if (string.IsNullOrWhiteSpace(settings.WebHookSecret))
                {
                    _logger.LogError("Webhook secret is not configured");
                    return StatusCode(StatusCodes.Status400BadRequest);
                }

                var sigParts = BtcPaySig?.Split('=', 2);
                if (sigParts is null || sigParts.Length != 2 || sigParts[0] != "sha256" ||
                    !BtcPayService.CheckSecretKey(settings.WebHookSecret, jsonStr, sigParts[1]))
                {
                    _logger.LogError("Bad secret key");
                    return StatusCode(StatusCodes.Status400BadRequest);
                }

                // BTCPay sends webhooks for every invoice of the connected
                // store, and invoices created outside the checkout (point of
                // sale apps, pay buttons) can carry any orderId in their
                // metadata. Only an invoice that was created for this order
                // by a checkout or a payment retry may change it - every
                // attempt appends its invoice id to the order.
                var checkoutInvoiceIds = order.OrderTags
                    .Where(t => t.StartsWith("AuthorizationTransactionId#", StringComparison.Ordinal))
                    .Select(t => t.Split('#', 2)[1])
                    .ToHashSet();
                if (checkoutInvoiceIds.Count == 0)
                {
                    _logger.LogError("Invoice for order {0} was not created by BTCPay checkout", order.Id);
                    return StatusCode(StatusCodes.Status422UnprocessableEntity);
                }
                if (!checkoutInvoiceIds.Contains(webhookEvent.InvoiceId))
                {
                    _logger.LogInformation("Ignored webhook for invoice {0} because it was not created for order {1}", webhookEvent.InvoiceId, order.Id);
                    return Ok();
                }

                var invoice = await _btcPayService().GetInvoice(settings, webhookEvent.InvoiceId);
                await _btcPayService().UpdateOrderWithInvoice(order, invoice, webhookEvent);

                return StatusCode(StatusCodes.Status200OK);

            }
            catch (Exception ex)
            {
                _logger.LogError(ex.Message);
                return StatusCode(StatusCodes.Status400BadRequest);
            }
        }


        public IActionResult PaymentInfo()
        {
            return View();
        }

    }


}
