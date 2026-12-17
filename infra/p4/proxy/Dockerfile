# Proxy squid z allow-listą domen (konfiguracja jest wypalona w obrazie, bez montowania katalogów hosta).
FROM docker.io/ubuntu/squid:latest
COPY squid.conf /etc/squid/squid.conf
COPY allowed-domains.txt /etc/squid/allowed-domains.txt
COPY --chmod=0755 start-proxy.sh /usr/local/bin/start-proxy.sh
# checkout na Windows z core.autocrlf mógł dodać CR — squid i bash potrzebują LF
RUN sed -i 's/\r$//' /usr/local/bin/start-proxy.sh /etc/squid/squid.conf /etc/squid/allowed-domains.txt \
    && echo "# brak P4_DNS: resolver z /etc/resolv.conf" > /etc/squid/p4-dns.conf
# start-proxy.sh ustawia resolver DNS (P4_DNS) i przekazuje sterowanie do entrypointu obrazu bazowego
ENTRYPOINT ["/usr/local/bin/start-proxy.sh"]
CMD ["-f", "/etc/squid/squid.conf", "-NYC"]