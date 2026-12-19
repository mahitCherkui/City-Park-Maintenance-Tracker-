resource "aws_cloudwatch_log_group" "app" {
  for_each          = toset(["api", "dispatcher", "caddy", "ops", "notifier"])
  name              = "/parkops/${each.key}"
  retention_in_days = var.log_retention_days
}

resource "aws_cloudwatch_log_group" "flow" {
  name              = "/parkops/vpc-flow-rejects"
  retention_in_days = 14
}

resource "aws_sns_topic" "alarms" {
  name = "${local.name}-alarms"
}

resource "aws_sns_topic_subscription" "email" {
  count     = var.alarm_email == "" ? 0 : 1
  topic_arn = aws_sns_topic.alarms.arn
  protocol  = "email"
  endpoint  = var.alarm_email
}

# Hardware/hypervisor failure: let EC2 migrate the instance to healthy hardware.
resource "aws_cloudwatch_metric_alarm" "system_check" {
  alarm_name          = "${local.name}-system-status-check"
  alarm_description   = "EC2 system status check failed; auto-recovering instance"
  namespace           = "AWS/EC2"
  metric_name         = "StatusCheckFailed_System"
  dimensions          = { InstanceId = aws_instance.app.id }
  statistic           = "Maximum"
  period              = 60
  evaluation_periods  = 2
  threshold           = 1
  comparison_operator = "GreaterThanOrEqualToThreshold"
  alarm_actions       = ["arn:aws:automate:${var.region}:ec2:recover", aws_sns_topic.alarms.arn]
}

# Guest OS hang: reboot.
resource "aws_cloudwatch_metric_alarm" "instance_check" {
  alarm_name          = "${local.name}-instance-status-check"
  alarm_description   = "EC2 instance status check failed; rebooting"
  namespace           = "AWS/EC2"
  metric_name         = "StatusCheckFailed_Instance"
  dimensions          = { InstanceId = aws_instance.app.id }
  statistic           = "Maximum"
  period              = 60
  evaluation_periods  = 3
  threshold           = 1
  comparison_operator = "GreaterThanOrEqualToThreshold"
  alarm_actions       = ["arn:aws:automate:${var.region}:ec2:reboot", aws_sns_topic.alarms.arn]
}

resource "aws_cloudwatch_metric_alarm" "cpu" {
  alarm_name          = "${local.name}-cpu-high"
  alarm_description   = "Sustained high CPU on the ParkOps host"
  namespace           = "AWS/EC2"
  metric_name         = "CPUUtilization"
  dimensions          = { InstanceId = aws_instance.app.id }
  statistic           = "Average"
  period              = 300
  evaluation_periods  = 3
  threshold           = 85
  comparison_operator = "GreaterThanThreshold"
  alarm_actions       = [aws_sns_topic.alarms.arn]
  ok_actions          = [aws_sns_topic.alarms.arn]
}

# Structured logs from the API -> error-rate metric.
resource "aws_cloudwatch_log_metric_filter" "api_errors" {
  name           = "api-errors"
  log_group_name = aws_cloudwatch_log_group.app["api"].name
  pattern        = "{ ($.LogLevel = \"Error\") || ($.LogLevel = \"Critical\") }"

  metric_transformation {
    name          = "ApiErrorLogs"
    namespace     = "ParkOps"
    value         = "1"
    default_value = "0"
  }
}

resource "aws_cloudwatch_metric_alarm" "api_errors" {
  alarm_name          = "${local.name}-api-errors"
  alarm_description   = "API is logging errors; see the runbook"
  namespace           = "ParkOps"
  metric_name         = "ApiErrorLogs"
  statistic           = "Sum"
  period              = 300
  evaluation_periods  = 1
  threshold           = 10
  comparison_operator = "GreaterThanOrEqualToThreshold"
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.alarms.arn]
}

# 5xx from the edge proxy.
resource "aws_cloudwatch_log_metric_filter" "edge_5xx" {
  name           = "edge-5xx"
  log_group_name = aws_cloudwatch_log_group.app["caddy"].name
  pattern        = "{ $.status >= 500 }"

  metric_transformation {
    name          = "Edge5xx"
    namespace     = "ParkOps"
    value         = "1"
    default_value = "0"
  }
}

resource "aws_cloudwatch_metric_alarm" "edge_5xx" {
  alarm_name          = "${local.name}-edge-5xx"
  alarm_description   = "Residents or staff are getting 5xx responses"
  namespace           = "ParkOps"
  metric_name         = "Edge5xx"
  statistic           = "Sum"
  period              = 300
  evaluation_periods  = 2
  threshold           = 5
  comparison_operator = "GreaterThanOrEqualToThreshold"
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.alarms.arn]
}

# External uptime probe against the public readiness endpoint.
resource "aws_route53_health_check" "ready" {
  ip_address        = aws_eip.app.public_ip
  port              = 80
  type              = "HTTP"
  resource_path     = "/health/ready"
  failure_threshold = 3
  request_interval  = 30
  tags              = { Name = "${local.name}-ready" }
}

resource "aws_cloudwatch_dashboard" "ops" {
  dashboard_name = local.name
  dashboard_body = jsonencode({
    widgets = [
      {
        type = "metric", x = 0, y = 0, width = 12, height = 6
        properties = {
          title   = "Errors and 5xx"
          region  = var.region
          stat    = "Sum"
          period  = 300
          metrics = [["ParkOps", "ApiErrorLogs"], ["ParkOps", "Edge5xx"]]
        }
      },
      {
        type = "metric", x = 12, y = 0, width = 12, height = 6
        properties = {
          title   = "Host CPU"
          region  = var.region
          stat    = "Average"
          period  = 300
          metrics = [["AWS/EC2", "CPUUtilization", "InstanceId", aws_instance.app.id]]
        }
      },
      {
        type = "log", x = 0, y = 6, width = 24, height = 8
        properties = {
          title  = "Recent API errors"
          region = var.region
          query  = "SOURCE '/parkops/api' | fields @timestamp, Message, Exception | filter LogLevel in ['Error','Critical'] | sort @timestamp desc | limit 50"
        }
      }
    ]
  })
}
