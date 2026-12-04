-- Run by the local setup helper as the Compose database owner.
CREATE SCHEMA IF NOT EXISTS invoicedesk;
CREATE TABLE IF NOT EXISTS invoicedesk.receipts (
    delivery_id uuid PRIMARY KEY,
    payload_hash char(64) NOT NULL,
    payload jsonb NOT NULL,
    received_utc timestamptz NOT NULL DEFAULT now(),
    duplicate_count integer NOT NULL DEFAULT 0
);
REVOKE ALL ON SCHEMA invoicedesk FROM PUBLIC;
REVOKE ALL ON invoicedesk.receipts FROM PUBLIC;
GRANT USAGE ON SCHEMA invoicedesk TO invoicedesk_receiver;
GRANT SELECT, INSERT ON invoicedesk.receipts TO invoicedesk_receiver;
GRANT UPDATE (duplicate_count) ON invoicedesk.receipts TO invoicedesk_receiver;
