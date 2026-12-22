-- Minimal PostgreSQL contract used by the public reconciler tests.
-- The private API workflow also exercises the reconciler against its full Rails schema.
CREATE TABLE companies (id bigint PRIMARY KEY, title text);
CREATE TABLE portfolio_clients (
    id bigint PRIMARY KEY, title text, created_at timestamp, updated_at timestamp
);
CREATE TABLE fiscal_taxpayers (
    id bigserial PRIMARY KEY, fiscalable_type text, fiscalable_id bigint,
    name text, created_at timestamp, updated_at timestamp
);
CREATE TABLE currencies (id bigint PRIMARY KEY, iso_title text);
CREATE TABLE exchange_rates (id bigint PRIMARY KEY, currency_id bigint);
CREATE TABLE sales_series (id bigint PRIMARY KEY, title text);
CREATE TABLE sales_invoices (
    id bigint PRIMARY KEY, company_id bigint, portfolio_client_id bigint,
    portfolio_price_list_id bigint, exchange_rate_id bigint, sales_serie_id bigint,
    folio integer, status integer, total numeric, created_at timestamp, updated_at timestamp
);
CREATE TABLE fiscal_cfdis (
    id bigint PRIMARY KEY, company_id bigint, stampable_type text, stampable_id bigint,
    uuid text, re text, rr text, total text, status integer, "selloCFD" text,
    "fechaTimbrado" timestamp, cancelation_url text, sat_observation jsonb,
    sat_last_attempt_at timestamp, sat_last_attempt_uuid text, sat_last_error text,
    created_at timestamp, updated_at timestamp
);
CREATE TABLE audits (
    id bigserial PRIMARY KEY, auditable_type text, auditable_id bigint, action text,
    version integer, audited_changes jsonb, comment text, created_at timestamp
);
CREATE TABLE sat_reconciliation_reports (
    id bigserial PRIMARY KEY, business_date date NOT NULL UNIQUE, completed_at timestamp
);
CREATE TABLE sat_reconciliation_items (
    id bigserial PRIMARY KEY, report_id bigint, invoice_id bigint, cfdi_key bigint,
    details jsonb, UNIQUE (report_id, invoice_id, cfdi_key)
);
CREATE TABLE delayed_jobs (
    id bigserial PRIMARY KEY, priority integer, handler text, run_at timestamp,
    created_at timestamp, updated_at timestamp
);
