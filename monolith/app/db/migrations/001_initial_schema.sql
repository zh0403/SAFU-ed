-- SAFU-ed initial schema. Every time is UTC. Columns are explained in db/README.md.

CREATE TABLE organisations (
    org_id     VARCHAR(36)  NOT NULL PRIMARY KEY,
    org_name   VARCHAR(255) NOT NULL,
    approved   BOOLEAN      NOT NULL DEFAULT FALSE,
    created_at DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    updated_at DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
    UNIQUE KEY uq_org_name (org_name)
);

CREATE TABLE users (
    user_id       VARCHAR(36)  NOT NULL PRIMARY KEY,
    email         VARCHAR(255) NOT NULL,
    password_hash VARCHAR(255) NOT NULL,
    name          VARCHAR(255) NOT NULL,
    role          ENUM('CanteenStaff', 'CharityNGO', 'Volunteer', 'SchoolAdmin') NOT NULL,
    org_id        VARCHAR(36)  NOT NULL,
    created_at    DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    updated_at    DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
    UNIQUE KEY uq_email (email),
    FOREIGN KEY (org_id) REFERENCES organisations (org_id)
);

CREATE TABLE surplus (
    surplus_id         VARCHAR(36)  NOT NULL PRIMARY KEY,
    school_id          VARCHAR(36)  NOT NULL,
    created_by         VARCHAR(36)  NOT NULL,
    title              VARCHAR(255) NOT NULL,
    food_type          VARCHAR(255) NOT NULL,
    portions           INT          NOT NULL,
    tags               JSON         NOT NULL,
    ai_labels          JSON         NOT NULL,
    pickup_point       VARCHAR(255) NOT NULL,
    photo_key          VARCHAR(512) NULL,
    status             ENUM('AVAILABLE', 'CLAIMED', 'ASSIGNED', 'PICKED_UP',
                            'DELIVERED', 'EXPIRED', 'CANCELLED') NOT NULL DEFAULT 'AVAILABLE',
    pickup_deadline    DATETIME(6)  NOT NULL,
    request_delivery   BOOLEAN      NOT NULL DEFAULT TRUE,
    claimed_by_org_id  VARCHAR(36)  NULL,
    claimed_by_user_id VARCHAR(36)  NULL,
    claimed_at         DATETIME(6)  NULL,
    pickup_qr_token    VARCHAR(64)  NULL,
    volunteer_id       VARCHAR(36)  NULL,
    assigned_at        DATETIME(6)  NULL,
    picked_up_at       DATETIME(6)  NULL,
    delivered_at       DATETIME(6)  NULL,
    created_at         DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    updated_at         DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
    CONSTRAINT chk_portions CHECK (portions >= 1),
    -- Lets the expiry job find overdue AVAILABLE rows without reading the whole table.
    KEY idx_status_deadline (status, pickup_deadline),
    FOREIGN KEY (school_id) REFERENCES organisations (org_id),
    FOREIGN KEY (created_by) REFERENCES users (user_id),
    FOREIGN KEY (claimed_by_org_id) REFERENCES organisations (org_id),
    FOREIGN KEY (claimed_by_user_id) REFERENCES users (user_id),
    FOREIGN KEY (volunteer_id) REFERENCES users (user_id)
);

CREATE TABLE alert_preferences (
    user_id          VARCHAR(36)  NOT NULL PRIMARY KEY,
    email            VARCHAR(255) NOT NULL,
    tags             JSON         NOT NULL,
    enabled          BOOLEAN      NOT NULL,
    subscription_arn VARCHAR(512) NULL,
    created_at       DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    updated_at       DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
    FOREIGN KEY (user_id) REFERENCES users (user_id)
);
