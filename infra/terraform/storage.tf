# Nightly SQLite backups and the Tableau reporting lake.

resource "aws_s3_bucket" "backups" {
  bucket_prefix = "${local.name}-backups-"
  force_destroy = false
}

resource "aws_s3_bucket" "reporting" {
  bucket_prefix = "${local.name}-reporting-"
  force_destroy = false
}

resource "aws_s3_bucket" "athena_results" {
  bucket_prefix = "${local.name}-athena-"
  force_destroy = true
}

locals {
  buckets = {
    backups        = aws_s3_bucket.backups.id
    reporting      = aws_s3_bucket.reporting.id
    athena_results = aws_s3_bucket.athena_results.id
  }
}

resource "aws_s3_bucket_public_access_block" "all" {
  for_each                = local.buckets
  bucket                  = each.value
  block_public_acls       = true
  block_public_policy     = true
  ignore_public_acls      = true
  restrict_public_buckets = true
}

resource "aws_s3_bucket_server_side_encryption_configuration" "all" {
  for_each = local.buckets
  bucket   = each.value

  rule {
    apply_server_side_encryption_by_default {
      sse_algorithm = "AES256"
    }
  }
}

resource "aws_s3_bucket_ownership_controls" "all" {
  for_each = local.buckets
  bucket   = each.value

  rule {
    object_ownership = "BucketOwnerEnforced"
  }
}

resource "aws_s3_bucket_versioning" "backups" {
  bucket = aws_s3_bucket.backups.id
  versioning_configuration {
    status = "Enabled"
  }
}

resource "aws_s3_bucket_lifecycle_configuration" "backups" {
  bucket = aws_s3_bucket.backups.id

  rule {
    id     = "expire-old-backups"
    status = "Enabled"
    filter {}

    transition {
      days          = 7
      storage_class = "STANDARD_IA"
    }

    expiration {
      days = var.backup_retention_days
    }

    noncurrent_version_expiration {
      noncurrent_days = 7
    }
  }
}

resource "aws_s3_bucket_lifecycle_configuration" "athena_results" {
  bucket = aws_s3_bucket.athena_results.id

  rule {
    id     = "expire-query-results"
    status = "Enabled"
    filter {}

    expiration {
      days = 7
    }
  }
}

resource "aws_s3_bucket_policy" "tls_only" {
  for_each = local.buckets
  bucket   = each.value

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid       = "DenyInsecureTransport"
      Effect    = "Deny"
      Principal = "*"
      Action    = "s3:*"
      Resource  = ["arn:aws:s3:::${each.value}", "arn:aws:s3:::${each.value}/*"]
      Condition = { Bool = { "aws:SecureTransport" = "false" } }
    }]
  })

  depends_on = [aws_s3_bucket_public_access_block.all]
}

# Application secrets.
resource "random_password" "jwt" {
  length  = 64
  special = false
}

resource "random_password" "notifier" {
  length  = 48
  special = false
}

resource "aws_ssm_parameter" "notifier_internal_token" {
  name        = "${local.ssm_prefix}/notifier-internal-token"
  description = "Shared secret between the API and the notifier for the internal outbox API"
  type        = "SecureString"
  value       = random_password.notifier.result

  lifecycle {
    ignore_changes = [value]
  }
}

resource "aws_ssm_parameter" "jwt_signing_key" {
  name        = "${local.ssm_prefix}/jwt-signing-key"
  description = "HMAC key used to sign staff access tokens"
  type        = "SecureString"
  value       = random_password.jwt.result

  lifecycle {
    ignore_changes = [value] # rotated out-of-band; see docs/RUNBOOK.md
  }
}
