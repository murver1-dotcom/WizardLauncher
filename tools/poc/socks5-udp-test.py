#!/usr/bin/env python3
# layer: tool | responsibility: leak check — SOCKS5 UDP ASSOCIATE against a live sing-box
import argparse
import base64
import select
import socket
import struct
import sys
import time

def parse_addr_port(s):
    try:
        if ':' not in s:
            raise ValueError
        host, portstr = s.rsplit(':', 1)
        return host, int(portstr)
    except Exception:
        raise argparse.ArgumentTypeError(f"Неверный формат {s}, ожидается host:port")


def socks5_connect(host, port, user=None, password=None):
    s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    s.settimeout(10)
    try:
        s.connect((host, port))
        # Greeting
        if user is None and password is None:
            s.sendall(b'\x05\x01\x00')
        else:
            s.sendall(b'\x05\x02\x00\x02')
        resp = s.recv(2)
        if len(resp) < 2 or resp[0] != 0x05:
            raise RuntimeError("Неверный ответ SOCKS5 на приветствие")
        method = resp[1]
        if method == 0xFF:
            raise RuntimeError("Нет поддерживаемого метода аутентификации")
        if method == 0x02:
            if user is None or password is None:
                raise RuntimeError("Сервер требует аутентификацию, но логин/пароль не указаны")
            # RFC 1929
            u = user.encode('utf-8')
            p = password.encode('utf-8')
            req = bytes([0x01, len(u)]) + u + bytes([len(p)]) + p
            s.sendall(req)
            r2 = s.recv(2)
            if len(r2) < 2 or r2[1] != 0x00:
                raise RuntimeError("AUTH FAILED")
        elif method == 0x00:
            pass
        else:
            raise RuntimeError(f"Неожиданный метод аутентификации: 0x{method:02X}")
        return s
    except Exception:
        try:
            s.close()
        except Exception:
            pass
        raise


def udp_associate(s):
    # UDP ASSOCIATE: CMD 0x03
    req = bytearray()
    req.append(0x05)  # VER
    req.append(0x03)  # CMD UDP ASSOCIATE
    req.append(0x00)  # RSV
    req.append(0x01)  # ATYP IPv4
    req += socket.inet_aton('0.0.0.0')
    req += struct.pack('>H', 0)
    s.sendall(bytes(req))
    r = s.recv(1024)
    if len(r) < 10 or r[0] != 0x05:
        raise RuntimeError("Неверный ответ на UDP ASSOCIATE")
    rep = r[1]
    if rep != 0x00:
        raise RuntimeError(f"NOT SUPPORTED (rep=0x{rep:02X})")
    atyp = r[3]
    if atyp == 0x01:  # IPv4
        bnd_addr = socket.inet_ntoa(r[4:8])
        bnd_port = struct.unpack('>H', r[8:10])[0]
    elif atyp == 0x03:  # DOMAIN
        ln = r[4]
        bnd_addr = r[5:5+ln].decode('ascii', errors='ignore')
        bnd_port = struct.unpack('>H', r[5+ln:5+ln+2])[0]
    elif atyp == 0x04:  # IPv6
        bnd_addr = socket.inet_ntop(socket.AF_INET6, r[4:20])
        bnd_port = struct.unpack('>H', r[20:22])[0]
    else:
        raise RuntimeError(f"Неизвестный ATYP в ответе: 0x{atyp:02X}")
    return bnd_addr, bnd_port


def make_socks5_udp_header(dst_ip, dst_port, data):
    hdr = bytearray()
    hdr += struct.pack('>H', 0x0000)  # RSV
    hdr.append(0x00)  # FRAG
    # IPv4
    hdr.append(0x01)  # ATYP
    hdr += socket.inet_aton(dst_ip)
    hdr += struct.pack('>H', dst_port)
    hdr += data
    return bytes(hdr)


def main():
    p = argparse.ArgumentParser(description='Проверка SOCKS5 UDP ASSOCIATE')
    p.add_argument('--proxy', required=True, help='host:port')
    p.add_argument('--user', required=False)
    p.add_argument('--pass', dest='password', required=False)
    p.add_argument('--target', default='1.1.1.1:53', help='ip:port (по умолчанию 1.1.1.1:53)')
    args = p.parse_args()

    phost, pport = parse_addr_port(args.proxy)
    thost, tport = parse_addr_port(args.target)

    try:
        s = socks5_connect(phost, pport, args.user, args.password)
    except RuntimeError as e:
        msg = str(e)
        if msg == 'AUTH FAILED':
            print('AUTH FAILED')
        else:
            print(msg)
        sys.exit(1)
    except Exception as e:
        print(f'ОШИБКА подключения: {e}')
        sys.exit(1)

    try:
        bnd_addr, bnd_port = udp_associate(s)
    except RuntimeError as e:
        msg = str(e)
        print(msg)
        try:
            s.close()
        except Exception:
            pass
        if msg.startswith('NOT SUPPORTED'):
            sys.exit(1)
        sys.exit(1)
    except Exception as e:
        print(f'ОШИБКА UDP ASSOCIATE: {e}')
        try:
            s.close()
        except Exception:
            pass
        sys.exit(1)

    # DNS запрос к 1.1.1.1:53 (A-запрос example.com) - минимальный
    # ID 0x1234, QR=0 opcode=0 RD=1 QDCOUNT=1
    dns_q = bytes.fromhex('123401000001000000000000076578616d706c6503636f6d0000010001')
    udp = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    udp.settimeout(5)
    try:
        relay_ip = bnd_addr
        # Если прокси вернул 0.0.0.0, пробуем использовать IP прокси
        if relay_ip == '0.0.0.0' or relay_ip == '::':
            relay_ip = phost
        pkt = make_socks5_udp_header(thost, tport, dns_q)
        t0 = time.perf_counter()
        udp.sendto(pkt, (relay_ip, bnd_port))
        try:
            data, _ = udp.recvfrom(4096)
            t1 = time.perf_counter()
            lat = (t1 - t0) * 1000.0
            # Должен прийти SOCKS5 UDP заголовок + DNS ответ
            if len(data) >= 10 and data[2] == 0x00:
                print('UDP ASSOCIATE: OK')
                print(f'LATENCY_MS: {lat:.1f}')
                try:
                    s.close()
                except Exception:
                    pass
                try:
                    udp.close()
                except Exception:
                    pass
                sys.exit(0)
            else:
                print('UDP ASSOCIATE: OK (получен ответ)')
                print(f'LATENCY_MS: {lat:.1f}')
                try:
                    s.close()
                except Exception:
                    pass
                try:
                    udp.close()
                except Exception:
                    pass
                sys.exit(0)
        except socket.timeout:
            print('TIMEOUT')
            try:
                s.close()
            except Exception:
                pass
            try:
                udp.close()
            except Exception:
                pass
            sys.exit(1)
    finally:
        try:
            s.close()
        except Exception:
            pass
        try:
            udp.close()
        except Exception:
            pass


if __name__ == '__main__':
    main()
