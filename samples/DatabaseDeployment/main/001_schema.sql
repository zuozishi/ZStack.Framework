CREATE TABLE order_states (
    code TEXT PRIMARY KEY NOT NULL,
    label TEXT NOT NULL
);

CREATE TABLE orders (
    id INTEGER PRIMARY KEY,
    label TEXT NOT NULL
);
