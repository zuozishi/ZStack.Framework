ALTER TABLE orders ADD COLUMN status TEXT REFERENCES order_states(code);
CREATE INDEX ix_orders_status ON orders(status);
