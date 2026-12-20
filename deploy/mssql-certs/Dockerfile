FROM alpine:3.20.6
RUN apk add --no-cache openssl
COPY make-certs.sh /make-certs.sh
ENTRYPOINT ["/bin/sh", "/make-certs.sh"]
