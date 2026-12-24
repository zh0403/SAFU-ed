import pytest

import expire_surplus
from shared import aws

NOW = "2027-01-02T06:00:00Z"
PAST = "2027-01-02T05:00:00Z"
FUTURE = "2027-01-02T07:00:00Z"
CREATED = "2027-01-02T04:00:00Z"


@pytest.fixture(autouse=True)
def fixed_time(monkeypatch):
    monkeypatch.setattr(expire_surplus, "utc_now", lambda: NOW)


@pytest.fixture
def surplus(tables):
    return tables.Table("Surplus")


def add(table, surplus_id, status, deadline):
    item = {
        "surplusId": surplus_id,
        "status": status,
        "pickupDeadline": deadline,
        "updatedAt": CREATED,
    }
    table.put_item(Item=item)
    return item


def get(table, surplus_id):
    return table.get_item(Key={"surplusId": surplus_id})["Item"]


def test_expires_only_overdue_available(surplus):
    add(surplus, "overdue", "AVAILABLE", PAST)
    future = add(surplus, "future", "AVAILABLE", FUTURE)
    claimed = add(surplus, "claimed", "CLAIMED", PAST)
    assert expire_surplus.handler({}, None) == {"expired": 1}
    assert get(surplus, "overdue")["status"] == "EXPIRED"
    assert get(surplus, "overdue")["updatedAt"] == NOW
    assert get(surplus, "future") == future
    assert get(surplus, "claimed") == claimed


def test_deadline_equal_to_now_expires(surplus):
    add(surplus, "s1", "AVAILABLE", NOW)
    assert expire_surplus.handler({}, None) == {"expired": 1}


def test_claim_wins_race(surplus):
    claimed = add(surplus, "s1", "CLAIMED", PAST)
    assert expire_surplus.expire_item(surplus, "s1", NOW) is False
    assert get(surplus, "s1") == claimed


def test_extended_deadline_wins_race(surplus):
    extended = add(surplus, "s1", "AVAILABLE", FUTURE)
    assert expire_surplus.expire_item(surplus, "s1", NOW) is False
    assert get(surplus, "s1") == extended


def test_processes_all_pages(surplus, monkeypatch):
    add(surplus, "s1", "AVAILABLE", PAST)
    add(surplus, "s2", "AVAILABLE", PAST)

    class OneItemPerPage:
        """The real table, but limited to one item per query page."""

        def query(self, **kwargs):
            return surplus.query(**kwargs, Limit=1)

        def update_item(self, **kwargs):
            return surplus.update_item(**kwargs)

    monkeypatch.setattr(aws, "table", lambda env_var: OneItemPerPage())
    assert expire_surplus.handler({}, None) == {"expired": 2}
    assert get(surplus, "s1")["status"] == get(surplus, "s2")["status"] == "EXPIRED"
