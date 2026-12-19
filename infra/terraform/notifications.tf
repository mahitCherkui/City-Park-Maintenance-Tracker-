# Resident notifications: the Go notifier sends email through SES and SMS through SNS.
# Both are opt-in; with neither configured the notifier runs in log-only mode.

locals {
  notifications_live = var.notification_email_from != "" || var.notification_sms_enabled
  public_base_url    = var.public_base_url != "" ? var.public_base_url : "https://${var.site_address}"
  email_domain       = var.notification_email_from != "" ? split("@", var.notification_email_from)[1] : ""
}

# Domain identity: add the DKIM CNAMEs from the output to DNS, then request SES production access.
resource "aws_sesv2_email_identity" "notifications" {
  count          = var.notification_email_from != "" ? 1 : 0
  email_identity = local.email_domain
}

resource "aws_sesv2_configuration_set" "notifications" {
  count                  = var.notification_email_from != "" ? 1 : 0
  configuration_set_name = "${var.project}-${var.environment}-notifications"

  reputation_options {
    reputation_metrics_enabled = true
  }
  suppression_options {
    suppressed_reasons = ["BOUNCE", "COMPLAINT"] # never retry addresses that bounced or complained
  }
}

data "aws_iam_policy_document" "notifier" {
  count = local.notifications_live ? 1 : 0

  dynamic "statement" {
    for_each = var.notification_email_from != "" ? [1] : []
    content {
      sid     = "SendResidentEmail"
      actions = ["ses:SendEmail"]
      resources = [
        aws_sesv2_email_identity.notifications[0].arn,
        aws_sesv2_configuration_set.notifications[0].arn,
      ]
      condition {
        test     = "StringEquals"
        variable = "ses:FromAddress"
        values   = [var.notification_email_from]
      }
    }
  }

  dynamic "statement" {
    for_each = var.notification_sms_enabled ? [1] : []
    content {
      sid       = "SendResidentSms"
      actions   = ["sns:Publish"]
      resources = ["*"] # direct-to-phone publishes have no topic ARN
    }
  }
}

resource "aws_iam_role_policy" "notifier" {
  count  = local.notifications_live ? 1 : 0
  name   = "notifier"
  role   = aws_iam_role.app.id
  policy = data.aws_iam_policy_document.notifier[0].json
}

# Alert when messages are being dropped (permanent failures) or the notifier cannot reach the API.
resource "aws_cloudwatch_log_metric_filter" "notifier_failures" {
  name           = "${var.project}-notifier-permanent-failures"
  log_group_name = aws_cloudwatch_log_group.app["notifier"].name
  pattern        = "{ $.msg = \"delivery failed permanently\" }"

  metric_transformation {
    name      = "NotifierPermanentFailures"
    namespace = "ParkOps"
    value     = "1"
  }
}

resource "aws_cloudwatch_metric_alarm" "notifier_failures" {
  alarm_name          = "${var.project}-${var.environment}-notifier-failures"
  alarm_description   = "Resident notifications are failing permanently. See docs/RUNBOOK.md (Notifications)."
  namespace           = "ParkOps"
  metric_name         = "NotifierPermanentFailures"
  statistic           = "Sum"
  period              = 900
  evaluation_periods  = 1
  threshold           = 5
  comparison_operator = "GreaterThanOrEqualToThreshold"
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.alarms.arn]
}
