// Command notifier delivers resident notifications from the ParkOps outbox.
//
// It polls the API's internal queue, renders each message and sends it through Amazon SES
// (email) and Amazon SNS (SMS), or logs it when NOTIFIER_SENDER=log (the default, for
// development). Configuration comes from the environment; see services/notifier/README.md.
package main

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"log/slog"
	"net"
	"net/http"
	"os"
	"os/signal"
	"strconv"
	"syscall"
	"time"

	"github.com/aws/aws-sdk-go-v2/config"
	"github.com/aws/aws-sdk-go-v2/service/sesv2"
	"github.com/aws/aws-sdk-go-v2/service/sns"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/notifier/internal/metrics"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/notifier/internal/outbox"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/notifier/internal/sender"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/notifier/internal/templates"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/notifier/internal/worker"
)

var version = "dev"

func main() {
	healthcheck := flag.Bool("healthcheck", false, "probe the local /healthz endpoint and exit (container HEALTHCHECK)")
	flag.Parse()
	addr := env("NOTIFIER_ADDR", ":8082")
	if *healthcheck {
		os.Exit(probe(addr))
	}

	log := slog.New(slog.NewJSONHandler(os.Stdout, nil)).With("service", "notifier", "version", version)
	if err := run(log, addr); err != nil {
		log.Error("fatal", "err", err)
		os.Exit(1)
	}
}

func run(log *slog.Logger, addr string) error {
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()

	token := os.Getenv("NOTIFIER_INTERNAL_TOKEN")
	if len(token) < 16 {
		return errors.New("NOTIFIER_INTERNAL_TOKEN must be set (16+ characters)")
	}
	loc, err := time.LoadLocation(env("NOTIFIER_TIMEZONE", "America/Denver"))
	if err != nil {
		return fmt.Errorf("NOTIFIER_TIMEZONE: %w", err)
	}
	renderer, err := templates.NewRenderer(env("PUBLIC_BASE_URL", "http://localhost:8080"), loc)
	if err != nil {
		return err
	}
	senders, err := buildSenders(ctx, log)
	if err != nil {
		return err
	}

	reg := metrics.New()
	reg.Describe("parkops_notifier_sent_total", "Notifications delivered, by channel.")
	reg.Describe("parkops_notifier_failed_total", "Failed delivery attempts, by channel and kind.")
	reg.Describe("parkops_notifier_deduplicated_total", "Re-claimed messages acknowledged without resending.")
	reg.Describe("parkops_notifier_poll_errors_total", "Failed claims against the API.")
	reg.Describe("parkops_notifier_report_errors_total", "Results that could not be reported to the API.")

	w := &worker.Worker{
		Queue:       outbox.New(env("PARKOPS_API_URL", "http://api:8080"), token),
		Senders:     senders,
		Renderer:    renderer,
		Metrics:     reg,
		Log:         log,
		BatchSize:   envInt("NOTIFIER_BATCH", 20),
		Concurrency: envInt("NOTIFIER_CONCURRENCY", 4),
		Interval:    time.Duration(envInt("NOTIFIER_POLL_SECONDS", 5)) * time.Second,
		MaxBackoff:  time.Minute,
	}

	mux := http.NewServeMux()
	mux.Handle("GET /metrics", reg)
	mux.HandleFunc("GET /healthz", func(rw http.ResponseWriter, _ *http.Request) {
		if !w.Healthy(time.Now()) {
			http.Error(rw, "not polling the API", http.StatusServiceUnavailable)
			return
		}
		fmt.Fprintln(rw, "ok")
	})
	srv := &http.Server{Addr: addr, Handler: mux, ReadHeaderTimeout: 5 * time.Second}
	go func() {
		if err := srv.ListenAndServe(); err != nil && !errors.Is(err, http.ErrServerClosed) {
			log.Error("metrics server", "err", err)
			stop()
		}
	}()

	log.Info("notifier started", "addr", addr, "sender", env("NOTIFIER_SENDER", "log"))
	w.Run(ctx)

	log.Info("shutting down")
	sctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	return srv.Shutdown(sctx)
}

func buildSenders(ctx context.Context, log *slog.Logger) (sender.ByChannel, error) {
	switch mode := env("NOTIFIER_SENDER", "log"); mode {
	case "log":
		l := sender.Log{Logger: log}
		return sender.ByChannel{"email": l, "sms": l}, nil
	case "aws":
		cfg, err := config.LoadDefaultConfig(ctx, config.WithEC2IMDSRegion())
		if err != nil {
			return nil, fmt.Errorf("aws config: %w", err)
		}
		out := sender.ByChannel{}
		if from := os.Getenv("NOTIFIER_EMAIL_FROM"); from != "" {
			out["email"] = sender.SES{Client: sesv2.NewFromConfig(cfg), From: from, ConfigurationSet: os.Getenv("NOTIFIER_SES_CONFIGURATION_SET")}
		}
		if os.Getenv("NOTIFIER_SMS_ENABLED") == "true" {
			out["sms"] = sender.SNS{Client: sns.NewFromConfig(cfg), SenderID: os.Getenv("NOTIFIER_SMS_SENDER_ID")}
		}
		if len(out) == 0 {
			return nil, errors.New("NOTIFIER_SENDER=aws needs NOTIFIER_EMAIL_FROM and/or NOTIFIER_SMS_ENABLED=true")
		}
		return out, nil
	default:
		return nil, fmt.Errorf("NOTIFIER_SENDER must be log or aws, got %q", mode)
	}
}

func probe(addr string) int {
	host, port, err := net.SplitHostPort(addr)
	if err != nil {
		return 1
	}
	if host == "" {
		host = "127.0.0.1"
	}
	c := http.Client{Timeout: 3 * time.Second}
	resp, err := c.Get("http://" + net.JoinHostPort(host, port) + "/healthz")
	if err != nil {
		return 1
	}
	resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		return 1
	}
	return 0
}

func env(k, def string) string {
	if v := os.Getenv(k); v != "" {
		return v
	}
	return def
}

func envInt(k string, def int) int {
	if v, err := strconv.Atoi(os.Getenv(k)); err == nil && v > 0 {
		return v
	}
	return def
}
