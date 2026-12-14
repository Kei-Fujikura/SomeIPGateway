#include <vsomeip/vsomeip.hpp>
#include <iostream>
#include <thread>
#include <chrono>

int main() {
    auto runtime = vsomeip::runtime::get();
    auto app = runtime->create_application("loopback-fixture");
    if (!app->init()) return 2;
    app->register_message_handler(0x1234, 1, 4, [app,runtime](const std::shared_ptr<vsomeip::message>& request) {
        if (request->get_message_type()!=vsomeip::message_type_e::MT_REQUEST) return;
        auto response=runtime->create_response(request);
        response->set_payload(request->get_payload());
        app->send(response);
        std::cout<<"echo "<<request->get_payload()->get_length()<<" bytes"<<std::endl;
    });
    app->register_state_handler([app](vsomeip::state_type_e state){
        if(state==vsomeip::state_type_e::ST_REGISTERED){
            app->offer_service(0x1234,1,1,0);
            std::cout<<"ready"<<std::endl;
        }
    });
    std::thread timeout([app]{
        std::this_thread::sleep_for(std::chrono::seconds(60));
        app->stop_offer_service(0x1234,1);
        app->stop();
    });
    app->start();
    timeout.join();
    app->clear_all_handler();
}
