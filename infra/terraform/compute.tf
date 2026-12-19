data "aws_ssm_parameter" "al2023" {
  name = "/aws/service/ami-amazon-linux-latest/al2023-ami-kernel-default-x86_64"
}

resource "aws_instance" "app" {
  ami                    = data.aws_ssm_parameter.al2023.value
  instance_type          = var.instance_type
  subnet_id              = aws_subnet.public.id
  vpc_security_group_ids = [aws_security_group.app.id]
  iam_instance_profile   = aws_iam_instance_profile.app.name
  monitoring             = true

  user_data_replace_on_change = false
  user_data = templatefile("${path.module}/user_data.sh.tftpl", {
    ssm_prefix       = local.ssm_prefix
    backup_bucket    = aws_s3_bucket.backups.id
    reporting_bucket = aws_s3_bucket.reporting.id
    site_address     = var.site_address
    notifier_settings = join("\n", compact([
      local.notifications_live ? "NOTIFIER_SENDER=aws" : "NOTIFIER_SENDER=log",
      var.notification_email_from != "" ? "NOTIFIER_EMAIL_FROM=${var.notification_email_from}" : "",
      var.notification_email_from != "" ? "NOTIFIER_SES_CONFIGURATION_SET=${aws_sesv2_configuration_set.notifications[0].configuration_set_name}" : "",
      var.notification_sms_enabled ? "NOTIFIER_SMS_ENABLED=true" : "",
      "PUBLIC_BASE_URL=${local.public_base_url}",
    ]))
  })

  metadata_options {
    http_tokens                 = "required" # IMDSv2 only
    http_put_response_hop_limit = 2          # allow containers to reach IMDS for awslogs
    http_endpoint               = "enabled"
  }

  root_block_device {
    volume_type           = "gp3"
    volume_size           = 30
    encrypted             = true
    delete_on_termination = false # the SQLite database lives here
    tags = {
      Name     = "${local.name}-root"
      Snapshot = "daily"
    }
  }

  lifecycle {
    ignore_changes = [ami] # AMI updates are rolled deliberately, not on every plan
  }

  tags = { Name = local.name }
}

resource "aws_eip" "app" {
  domain   = "vpc"
  instance = aws_instance.app.id
  tags     = { Name = local.name }
}

# Daily EBS snapshots as a second, independent recovery path alongside S3 SQLite backups.
data "aws_iam_policy_document" "dlm_assume" {
  statement {
    actions = ["sts:AssumeRole"]
    principals {
      type        = "Service"
      identifiers = ["dlm.amazonaws.com"]
    }
  }
}

resource "aws_iam_role" "dlm" {
  name               = "${local.name}-dlm"
  assume_role_policy = data.aws_iam_policy_document.dlm_assume.json
}

resource "aws_iam_role_policy_attachment" "dlm" {
  role       = aws_iam_role.dlm.name
  policy_arn = "arn:aws:iam::aws:policy/service-role/AWSDataLifecycleManagerServiceRole"
}

resource "aws_dlm_lifecycle_policy" "daily" {
  description        = "${local.name} daily EBS snapshots"
  execution_role_arn = aws_iam_role.dlm.arn
  state              = "ENABLED"

  policy_details {
    resource_types = ["VOLUME"]
    target_tags    = { Snapshot = "daily" }

    schedule {
      name = "daily-7d"
      create_rule {
        interval      = 24
        interval_unit = "HOURS"
        times         = ["09:00"]
      }
      retain_rule {
        count = 7
      }
      copy_tags = true
    }
  }
}
