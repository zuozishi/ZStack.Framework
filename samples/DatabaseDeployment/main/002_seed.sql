INSERT INTO order_states (code, label)
VALUES ('pending', '待处理'), ('paid', '已付款')
ON CONFLICT (code) DO NOTHING;
