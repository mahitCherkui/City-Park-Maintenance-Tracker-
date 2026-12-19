variable "project" {
  description = "Short project name used as a resource prefix."
  type        = string
  default     = "parkops"
}

variable "environment" {
  description = "Deployment environment name."
  type        = string
  default     = "prod"
}

variable "region" {
  description = "AWS region."
  type        = string
  default     = "us-west-2"
}

variable "instance_type" {
  description = "EC2 instance type for the application host."
  type        = string
  default     = "t3.small"
}

variable "vpc_cidr" {
  type    = string
  default = "10.42.0.0/16"
}

variable "site_address" {
  description = "Caddy site address: a domain name for automatic HTTPS, or \":80\" for plain HTTP."
  type        = string
  default     = ":80"
}

variable "github_repository" {
  description = "owner/name of the GitHub repository allowed to deploy via OIDC."
  type        = string
  default     = "mahitCherkui/City-Park-Maintenance-Tracker-"
}

variable "create_github_oidc_provider" {
  description = "Create the GitHub OIDC provider (only one may exist per account)."
  type        = bool
  default     = true
}

variable "alarm_email" {
  description = "E-mail address subscribed to operational alarms. Empty to skip."
  type        = string
  default     = ""
}

variable "notification_email_from" {
  description = "Verified SES sender for resident emails, e.g. parks@example.org. Empty keeps the notifier in log-only mode for email."
  type        = string
  default     = ""
}

variable "notification_sms_enabled" {
  description = "Send resident SMS through SNS. Requires an SNS SMS sandbox exit / origination setup in the account."
  type        = bool
  default     = false
}

variable "public_base_url" {
  description = "Public URL residents use (links in notifications). Defaults to https://<site_address>."
  type        = string
  default     = ""
}

variable "backup_retention_days" {
  type    = number
  default = 35
}

variable "log_retention_days" {
  type    = number
  default = 30
}
