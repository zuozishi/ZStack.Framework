# 订单默认值

`defaults/orders.json` 提供 `Orders:DefaultStatus`。可在 `environments/Production/orders.json` 中设置生产环境的值，也可使用环境变量 `Orders__DefaultStatus` 或命令行 `--Orders:DefaultStatus=ready` 覆盖。启动时该值必须非空。

应用以可执行文件所在目录作为内容根目录。发布时一并复制 JSON 和 INI 文件。
