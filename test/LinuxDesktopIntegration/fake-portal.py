import asyncio
import os
from dbus_next.aio import MessageBus
from dbus_next.service import ServiceInterface, method, dbus_property, signal
from dbus_next.constants import PropertyAccess, MessageType
from dbus_next import Message, Variant

ROOT = '/org/freedesktop/portal/desktop'

class Request(ServiceInterface):
    def __init__(self, bus, path):
        super().__init__('org.freedesktop.portal.Request')
        self.bus, self.path = bus, path

    @method()
    def Close(self):
        print('REQUEST_CLOSE', self.path, flush=True)
        self.bus.send(Message.new_signal(self.path, self.name, 'Response', 'ua{sv}', [1, {}]))

class Session(ServiceInterface):
    def __init__(self, path):
        super().__init__('org.freedesktop.portal.Session')
        self.path = path
        self.closed = False

    @method()
    def Close(self):
        print('SESSION_CLOSE', self.path, flush=True)
        self.closed = True
        self.Closed({})

    @signal()
    def Closed(self, options) -> 'a{sv}':
        return options

class Portal(ServiceInterface):
    def __init__(self, bus):
        super().__init__('org.freedesktop.portal.GlobalShortcuts')
        self.bus = bus
        self.sender = ''
        self.mode = os.environ.get('FAKE_PORTAL_MODE', 'grant')
        self.sessions = {}

    @dbus_property(access=PropertyAccess.READ)
    def version(self) -> 'u':
        return 1

    def request(self, options, result, response=0):
        token = options['handle_token'].value
        sender = self.sender[1:].replace('.', '_')
        path = ROOT + '/request/' + sender + '/' + token
        self.bus.export(path, Request(self.bus, path))
        if result is not None:
            asyncio.get_running_loop().call_later(.2, lambda: self.bus.send(Message.new_signal(path, 'org.freedesktop.portal.Request', 'Response', 'ua{sv}', [response, result])))
        return path

    @method()
    def CreateSession(self, options: 'a{sv}') -> 'o':
        print('CREATE_SESSION', flush=True)
        sender = self.sender[1:].replace('.', '_')
        path = ROOT + '/session/' + sender + '/' + options['session_handle_token'].value
        self.sessions[path] = Session(path)
        self.bus.export(path, self.sessions[path])
        return self.request(options, {'session_handle': Variant('s', path)})

    @method()
    def BindShortcuts(self, session: 'o', shortcuts: 'a(sa{sv})', parent: 's', options: 'a{sv}') -> 'o':
        print('BIND_SHORTCUTS', len(shortcuts), [entry[1]['preferred_trigger'].value for entry in shortcuts], flush=True)
        if self.mode == 'deny':
            return self.request(options, {}, 2)
        if self.mode == 'cancel':
            return self.request(options, None)
        if self.mode == 'revoke-pending':
            asyncio.get_running_loop().call_later(.05, lambda: self.sessions[session].Closed({}))
            return self.request(options, None)
        entries = shortcuts if self.mode != 'subset' else shortcuts[:3]
        result = [[entry[0], {'trigger_description': Variant('s', 'Desktop-' + entry[0])}] for entry in entries]
        loop = asyncio.get_running_loop()
        for index in range(1, 20):
            loop.call_later(.4 + index * .1, lambda: self.Activated(session, 'Reset', 123, {}))
        if self.mode == 'revoke':
            loop.call_later(.7, lambda: self.sessions[session].Closed({}))
        if self.mode == 'change':
            loop.call_later(.7, lambda: self.ShortcutsChanged(session, [['Reset', {'trigger_description': Variant('s', 'Desktop-Changed')}]]))
        return self.request(options, {'shortcuts': Variant('a(sa{sv})', result)})

    @signal()
    def Activated(self, session, shortcut, timestamp, options) -> 'osta{sv}':
        return [session, shortcut, timestamp, options]

    @signal()
    def ShortcutsChanged(self, session, shortcuts) -> 'oa(sa{sv})':
        return [session, shortcuts]

async def main():
    bus = await MessageBus().connect()
    portal = Portal(bus)
    def record_sender(message):
        if message.message_type == MessageType.METHOD_CALL:
            portal.sender = message.sender
    bus.add_message_handler(record_sender)
    bus.export(ROOT, portal)
    await bus.request_name('org.freedesktop.portal.Desktop')
    print('FAKE_PORTAL_READY', flush=True)
    await asyncio.Future()

asyncio.run(main())
