#!/bin/bash
# Start proxy Fabryki poprawek. Kontener jest w dwóch sieciach (fabryka-net --internal i podman), a DNS sieci --internal
# odpowiada NXDOMAIN na nazwy zewnętrzne; kolejność serwerów w /etc/resolv.conf nie jest stała. Dlatego host przekazuje
# resolver sieci podman w P4_DNS, a squid używa go jawnie (dns_nameservers) zamiast /etc/resolv.conf.
set -euo pipefail

if [[ -n "${P4_DNS:-}" ]]; then
    if [[ ! "${P4_DNS}" =~ ^[0-9A-Fa-f:.\ ]+$ ]]; then
        echo "P4_DNS musi zawierać adresy IP serwerów DNS, a jest: ${P4_DNS}" >&2
        exit 2
    fi
    echo "dns_nameservers ${P4_DNS}" > /etc/squid/p4-dns.conf
else
    echo "# brak P4_DNS: resolver z /etc/resolv.conf" > /etc/squid/p4-dns.conf
fi

exec /usr/local/bin/entrypoint.sh "$@"
