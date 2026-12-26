INSERT INTO order_states (code, label)
VALUES ('pending', '待付款'), ('shipped', '已发货')
ON CONFLICT (code) DO UPDATE SET label = excluded.label;
